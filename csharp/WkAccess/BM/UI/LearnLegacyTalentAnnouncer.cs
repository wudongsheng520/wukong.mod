using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 根器页（UILearnLegacyTalentV2 / EnPageID.LearnLegacyTalent=31）朗读。
///
/// 2026-08-15 彻底摸底（反编译 IL 实锤，勿猜）：
/// - 页面类似背包：环形排列多个根器格子（DSLegacyTalentV2.LegacyItemDSList，键=1..6，
///   值=DSLegacyItem，含已收集与未收集），摇杆/方向键走 NavigationUseDir 切换选中
///   SelectedLegacyItemIdx（=选中格子的字典键），右侧详情 LegacyDetailView 更新。
/// - 关键坑：未收集格子的 LegacyInfo(GSUIBiProp&lt;LegacyAbility&gt;).Value == null，
///   且 VILegacyDetail 遇 LegacyTalentActiveNum==-1 直接显示空态、不更新 LegacyNameTxt
///   → LegacyNameTxt 会残留上一个根器的名字（"眼看喜"），不能作为名字来源/切换信号。
/// - 正确链路：选中格子 = LegacyItemDSList[SelectedLegacyItemIdx]；
///   已收集判据 = LegacyInfo.Value != null；名字 = GameDBRuntime.GetItemDesc(LegacyID).Name。
/// - 详情字段（已收集时正确）：LegacyNameTxt=名 / LegacyPassiveTxt=被动描述 /
///   LegacyTalentDescViewList[i].TalentNameTxt/TalentDescTxt=强化选项。
///
/// - 参悟模式：按 A 进入后 IsActiveDisplayMode 变 true，光标落在三个强化选项上，
///   DSLegacyDetail.SelectedDescPos=当前选中选项（0..2），方向键上下走
///   VILegacyDetail.CustomWidgetNav 改它；状态在 DSLegacyDetail.LegacyTalentStateList
///   （0未拥有/1隐藏/2锁定/3可参悟/4已参悟）。
///
/// 播报策略：切根器格子——已收集播"名字"，未收集播"未解锁"；Y 键——已收集播完整详情
/// （名。被动描述。强化选项一：名，描述…），未收集播"未解锁"；参悟模式——方向键移动
/// 强化选项光标时播"名字。状态。描述"，进入参悟模式也播当前项（盲人知道自己要朝哪个方向强化）。
///
/// <para><b>2026-10-08 六改：删掉 200ms 轮询，改挂游戏自己的回调</b>（用户要求：这一页也不许轮询）。
/// 反编译 <c>B1UI.GSUI/UILearnLegacyTalentV2.cs</c> 与 <c>VILegacyTalentDesc.cs</c> 实锤：
/// <c>BindValueToCustom(LegacyDataStore.SelectedLegacyItemIdx, OnChangeSelectedLegacyItemIdx)</c>
/// （UI:78，游戏回调 :116）＝挑根器格子；参悟模式里"光标落到哪个选项"＝
/// <c>VILegacyTalentDesc.cs:48</c> 的 <c>MainButton.OnGSButtonFocused += OnLegacyTalentDescFocused</c>
/// （:74）——就是**写 <c>SelectedDescPos</c> 的那一下**（:76），选项自带序号
/// <c>DSLegacyTalentDesc.TalentDescPos</c>（1 基 1/2/3，<c>VILegacyDetail.cs:51</c> 的
/// <c>for (i = 1; i &lt;= 3; i++)</c> 传进去的）直接可读。
/// 两个回调 + 构造，取代原来的 200ms 定时器；播报内容与判据都不变（连"只在参悟模式下念选项"
/// 这条闸也照旧），只是不再有延迟、不再空转。
/// 挂点见 <see cref="WkAccess.A11yMod.Patches.LearnLegacyPatch"/>。</para>
/// </summary>
public static class LearnLegacyTalentAnnouncer
{
    /// <summary>根器页播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _lastRootIdx = -1;   // 当前选中根器格子键（变化触发播报）
    static int _lastDescPos = -1;   // 当前选中强化选项下标（参悟模式，变化触发播报）

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.LearnLegacyTalent) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
    }

    static void StopListening()
    {
        _active = false;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 每 2 秒兜底调用，热重载后事件通道缺失时补启动）。
    /// 六改后这里**只判断"这一页在不在台上"**（补登记/收摊），不再读字段、不再播报。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) { if (_active) StopListening(); return; }
            bool isLegacy = topPage.GetType().Name == "UILearnLegacyTalentV2";
            if (!_active && isLegacy) TryStart();
            if (!_active) return;
            if (!isLegacy) StopListening();
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _lastRootIdx = -1;
        _lastDescPos = -1;
        A11yLog.Info("[LearnLegacy] 根器页监听启动（事件驱动，本页零定时器）");
    }

    // ── 事件入口（A11yMod\Patches\UILearnLegacyTalent.cs 的三个 postfix 调用；旧 200ms 轮询体已删除）──

    /// <summary>页面构造完成：复位去重记忆（根器页不播页名，首个格子照旧播）。
    /// 构造里的 <c>BindValueToCustom</c> 会当场回调一次选中事件，与旧轮询"打开后第一拍就播首格"
    /// 同一个效果——首格该念就念。</summary>
    public static void NotifyPageBuilt()
    {
        try
        {
            _active = true;
            _lastRootIdx = -1;
            _lastDescPos = -1;
            A11yLog.Info("[LearnLegacy] 根器页监听启动（事件驱动：选中格子/参悟选项回调，零定时器）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnLegacy] 构造钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>挑根器：<c>SelectedLegacyItemIdx</c> 变化 → 播名字 / "未解锁"。
    /// 已收集判据与名字来源与旧轮询逐字相同（LegacyInfo.Value != null；GetItemDesc(LegacyID).Name）。</summary>
    public static void NotifyRelicSelectionChanged(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _active = true;
            var legacyDs = ReadField(page, "LegacyDataStore");
            int idx = ReadBiPropInt(ReadField(legacyDs, "SelectedLegacyItemIdx")) ?? -1;
            if (idx < 0) return;
            if (idx == _lastRootIdx) return;
            _lastRootIdx = idx;

            var item = GetLegacyItem(legacyDs, idx);
            if (item == null) return;

            if (!IsCollected(item))
            {
                A11yLog.Info("[LearnLegacy] 根器: 未解锁");
                OnAnnounce?.Invoke("未解锁");
                return;
            }

            int legacyId = ReadIntField(item, "LegacyID");
            var name = BagItemTracker.ResolveItemName(legacyId);
            if (!string.IsNullOrEmpty(name))
            {
                A11yLog.Info($"[LearnLegacy] 根器: {name}");
                OnAnnounce?.Invoke(name!);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnLegacy] 选中格子处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>进参悟模式（<c>OnChangeDisplayMode</c> postfix）：只清一次选项去重记忆，
    /// 好让紧跟着那条"选项拿到聚焦"把光标所在项念出来——与旧轮询"进模式就播当前项"等价：
    /// 进模式必然伴随 <c>VILegacyDetail.FocusEnter</c> 的 <c>SetFocusOn()</c>（VILegacyDetail.cs:252/259），
    /// 而离开模式时页面把焦点送回根器按钮（UI:203），所以这次聚焦一定是真变化、回调必到。</summary>
    public static void NotifyDisplayModeChanged(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _active = true;
            if (IsActiveMode(page)) _lastDescPos = -1;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnLegacy] 参悟模式钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>参悟模式里光标落到某个选项（<c>VILegacyTalentDesc.OnLegacyTalentDescFocused</c> postfix）：
    /// 那个选项自己带序号 <c>TalentDescPos</c>（1 基），落到就播，同一个不重播。
    /// 方向键/手柄导航、鼠标悬停、进参悟模式时 <c>FocusEnter</c> 的 <c>SetFocusOn()</c> 三条路都走这里。</summary>
    public static void NotifyOptionFocused(GSUIView optionView)
    {
        try
        {
            if (optionView == null) return;
            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (page == null || page.GetType().Name != "UILearnLegacyTalentV2") return;
            _active = true;
            if (!IsActiveMode(page)) return;   // 还在挑根器：这一下与选项无关（旧轮询同一条闸）
            int pos = ReadOptionPosOf(optionView);
            if (pos <= 0 || pos == _lastDescPos) return;   // 光标没动不播（合法值 1/2/3）
            _lastDescPos = pos;
            AnnounceOption(page, pos);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnLegacy] 选项聚焦处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>此刻是否在参悟模式（LegacyDataStore.IsActiveDisplayMode）。</summary>
    static bool IsActiveMode(GSUIPage page)
    {
        try
        {
            var legacyDs = ReadField(page, "LegacyDataStore");
            return ReadBiPropBool(ReadField(legacyDs, "IsActiveDisplayMode"));
        }
        catch { return false; }
    }

    /// <summary>某个参悟选项自带的序号（DSLegacyTalentDesc.TalentDescPos，1 基 1/2/3）。</summary>
    static int ReadOptionPosOf(GSUIView optionView)
    {
        try
        {
            var ds = ReadField(optionView, "DataStore");
            var v = ReadField(ds, "TalentDescPos");
            return v == null ? -1 : Convert.ToInt32(v);
        }
        catch { return -1; }
    }

    /// <summary>播报当前选中的强化选项："名字。状态。描述"。</summary>
    static void AnnounceOption(GSUIPage page, int pos)
    {
        var text = BuildOptionText(page, pos);
        if (string.IsNullOrEmpty(text)) return;
        A11yLog.Info($"[LearnLegacy] 参悟选项[{pos}]: {text}");
        OnAnnounce?.Invoke(text!);
    }

    /// <summary>组装当前选项播报文本：TalentNameTxt + 状态 + TalentDescTxt。</summary>
    static string? BuildOptionText(GSUIPage page, int pos)
    {
        try
        {
            var detail = ReadField(page, "LegacyDetailView");
            var detailDs = ReadField(detail, "DataStore");
            var views = ReadField(detail, "LegacyTalentDescViewList") as System.Collections.IList;

            // SelectedDescPos 是 1 基（1=第一项/2=第二项/3=第三项），
            // LegacyTalentDescViewList / LegacyTalentStateList 是 0 基，所以下标要 pos-1。
            int idx = pos - 1;

            object? item = views != null && idx >= 0 && idx < views.Count ? views[idx] : null;
            var name = Clean(ReadFieldText(item, "TalentNameTxt"));
            var desc = Clean(ReadFieldText(item, "TalentDescTxt"));

            var states = ReadField(detailDs, "LegacyTalentStateList") as System.Collections.IList;
            var state = states != null && idx >= 0 && idx < states.Count
                ? TalentStateName(states[idx])
                : null;

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(name)) parts.Add(name!);
            if (!string.IsNullOrEmpty(state)) parts.Add(state!);
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>ELegacyTalentState（0未拥有/1隐藏/2锁定/3可参悟/4已参悟）→ 中文。</summary>
    static string? TalentStateName(object? state)
    {
        try
        {
            return Convert.ToInt32(state) switch
            {
                4 => "已参悟",
                3 => "可参悟",
                2 => "未解锁",
                1 => "不可用",
                _ => null,
            };
        }
        catch { return null; }
    }

    /// <summary>Y 键：当前根器详情。已收集→"名。被动描述。强化选项…"；未收集→"未解锁"。</summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null || top.GetType().Name != "UILearnLegacyTalentV2") return null;

            var legacyDs = ReadField(top, "LegacyDataStore");
            int idx = ReadBiPropInt(ReadField(legacyDs, "SelectedLegacyItemIdx")) ?? -1;
            if (idx < 0) return null;

            var item = GetLegacyItem(legacyDs, idx);
            if (item == null) return null;
            if (!IsCollected(item)) return "未解锁";

            int legacyId = ReadIntField(item, "LegacyID");
            var name = BagItemTracker.ResolveItemName(legacyId);
            if (string.IsNullOrEmpty(name)) return null;

            var detail = ReadField(top, "LegacyDetailView");
            var parts = new List<string> { name! };

            var rootDesc = Clean(ReadFieldText(detail, "LegacyPassiveTxt"));
            if (!string.IsNullOrEmpty(rootDesc)) parts.Add(rootDesc!);

            var list = ReadField(detail, "LegacyTalentDescViewList") as System.Collections.IList;
            if (list != null && list.Count > 0)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var optName = Clean(ReadFieldText(list[i], "TalentNameTxt"));
                    if (string.IsNullOrEmpty(optName)) continue;
                    var optDesc = Clean(ReadFieldText(list[i], "TalentDescTxt"));
                    parts.Add(string.IsNullOrEmpty(optDesc)
                        ? $"强化选项{i + 1}：{optName}"
                        : $"强化选项{i + 1}：{optName}，{optDesc}");
                }
            }

            return string.Join("。", parts);
        }
        catch { return null; }
    }

    // ── 数据读取 ──

    /// <summary>选中格子的 DSLegacyItem：LegacyItemDSList[SelectedLegacyItemIdx]。</summary>
    static object? GetLegacyItem(object legacyDs, int idx)
    {
        try
        {
            var dict = ReadField(legacyDs, "LegacyItemDSList") as System.Collections.IDictionary;
            return dict?[idx];
        }
        catch { return null; }
    }

    /// <summary>是否已收集：LegacyInfo(GSUIBiProp&lt;LegacyAbility&gt;).Value != null。</summary>
    static bool IsCollected(object item)
    {
        try
        {
            var legacyInfo = ReadField(item, "LegacyInfo");
            return ReadBiPropValue(legacyInfo) != null;
        }
        catch { return false; }
    }

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try { return obj?.GetType().GetField(name, _flags)?.GetValue(obj); }
        catch { return null; }
    }

    /// <summary>读字段上的 UTextBlock/URichTextBlock 文本。</summary>
    static string? ReadFieldText(object owner, string name)
        => ReadWidgetText(ReadField(owner, name));

    static string? ReadWidgetText(object? w)
    {
        if (w == null) return null;
        try
        {
            if (w is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (w is UnrealEngine.UMG.UWidget uw && uw.IsValidLowLevel())
            {
                var m = uw.GetType().GetMethod("GetText", Type.EmptyTypes);
                var t = m?.Invoke(uw, null)?.ToString();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            return null;
        }
        catch { return null; }
    }

    static int? ReadBiPropInt(object? prop)
    {
        if (prop == null) return null;
        try
        {
            object? v = null;
            var p = prop.GetType().GetProperty("Value");
            if (p != null) { try { v = p.GetValue(prop); } catch { } }
            if (v == null)
            {
                var f = prop.GetType().GetField("MValue", _flags);
                if (f != null) { try { v = f.GetValue(prop); } catch { } }
            }
            if (v is int i) return i;
            return null;
        }
        catch { return null; }
    }

    /// <summary>读 GSUIBiProp&lt;T&gt; 的引用值（Value 属性 → MValue 字段）。</summary>
    static object? ReadBiPropValue(object? prop)
    {
        if (prop == null) return null;
        try
        {
            var p = prop.GetType().GetProperty("Value");
            if (p != null) { try { return p.GetValue(prop); } catch { } }
            return prop.GetType().GetField("MValue", _flags)?.GetValue(prop);
        }
        catch { return null; }
    }

    /// <summary>读 GSUIBiProp&lt;bool&gt; 的值。</summary>
    static bool ReadBiPropBool(object? prop)
    {
        try
        {
            var v = ReadBiPropValue(prop);
            if (v is bool b) return b;
            if (v is int i) return i != 0;
        }
        catch { }
        return false;
    }

    static int ReadIntField(object obj, string name)
    {
        try
        {
            var f = obj.GetType().GetField(name, _flags);
            if (f?.GetValue(obj) is int i) return i;
            var p = obj.GetType().GetProperty(name, _flags);
            if (p?.GetValue(obj) is int pi) return pi;
        }
        catch { }
        return 0;
    }

    static string? Clean(string? s) => B1WidgetResolvers.CleanRichText(s);
}
