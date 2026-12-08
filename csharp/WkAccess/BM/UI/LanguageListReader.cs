using CommB1;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using b1.Localization;

namespace WkAccess.BM.UI;

/// <summary>
/// 设置 →「语言」下拉列表（15 项）的朗读辅助（2026-12-09）。
///
/// <para><b>为什么单独做一个类</b>：这一页是全设置菜单里唯一走「图片模式」的下拉列表
/// （反编译实锤 <c>VISettingMenuPage.InitDataStore</c> 里 <c>IsImage = (SettingType == 8)</c>，
/// 8 = <c>ResB1.UISettingConfigType.Localization</c>）。图片模式下
/// <c>VIModeBtnItem.InitDataStore</c> 只干三件事——按 <c>ConfigId</c> 取语言代码、给
/// <c>ImgIcon</c> 异步加载国旗贴图、把 <c>TxtName</c> 折叠起来——<b>从头到尾没有一次
/// TxtName.SetText(...)</b>。于是 15 行的文本全是蓝图模板里的占位值（实机听感＝每行都念
/// 「简体中文」），mod 原来的 <c>FindAnyText</c> 读到的就是它。</para>
///
/// <para><b>怎么拿到真名字</b>：不读控件文本，改按<b>行号</b>去游戏自己的语言表取——
/// <c>MenuListTemplateFunc.GetCultureList()[行号].CultureName</c>（玩家版 15 项，顺序＝列表行序，
/// 名字按当前界面语言解析，游戏以后加语言自动跟上，不写死个数）。行号来源见
/// <see cref="TryReadName"/> 的两级兜底。</para>
///
/// <para><b>不轮询</b>：全类没有一个定时器 / 后台线程 / 每帧检查 / 延时重试。触发点只有游戏
/// 自己的两个事件——建行（<c>VIModeBtnItem.InitDataStore</c> 后置，一页 15 次，见
/// <c>A11yMod/Patches/VIModeBtnItemInit.cs</c>）和焦点变化（提取器被调用的那一下）。</para>
///
/// <para><b>绝不念占位值</b>：两级都查不到行号时，这一行<b>不出声</b>（返回空串），而不是退回
/// <c>FindAnyText</c> 把模板占位读出去。</para>
/// </summary>
internal static class LanguageListReader
{
    /// <summary>「语言」这一项在 <c>ResB1.UISettingConfigType</c> 里的值。
    /// 反编译实锤：<c>VISettingMenuPage.InitDataStore</c> 用 <c>== 8</c> 判图片模式，
    /// 而 <c>MenuListTemplateFunc.GetLocatizationConfigItemList()</c> 缓存语言表时也是按 <c>8</c> 做键。</summary>
    const int LocalizationSettingType = 8;

    /// <summary>行控件类名前缀（<c>BI_ModeBtnItem_C</c>）。兜底数兄弟次序时只数这一种。</summary>
    const string RowClassPrefix = "BI_ModeBtnItem";

    /// <summary>按钮原生指针 → 行号（＝<c>ConfigFixedItem.ConfigId</c>，也就是语言表下标）。</summary>
    static readonly Dictionary<long, int> _rowIndex = new Dictionary<long, int>();
    static readonly object _sync = new object();

    static bool _loggedNoRegistry;   // 「建行钩子没触发」只记一次
    static bool _loggedNoIndex;      // 「两级全失败」只记一次

    /// <summary>表里现在有几行（排查用；正常一页 = 15）。</summary>
    public static int RegisteredCount { get { lock (_sync) return _rowIndex.Count; } }

    /// <summary>清表（页面重开 / 热重载 / 卸载）。只清，不读任何控件、不念任何话。</summary>
    public static void Reset()
    {
        lock (_sync) _rowIndex.Clear();
    }

    /// <summary>建行时记一笔：这个按钮 = 第几项。只由 <c>VIModeBtnItem.InitDataStore</c> 后置调用，
    /// 且只在 <c>IsImage == true</c>（＝只有语言这一页）时调用。</summary>
    public static void Remember(BUI_Button? btn, int configId)
    {
        if (btn == null || configId < 0) return;
        long key;
        try { key = btn.Address.ToInt64(); } catch { return; }
        if (key == 0) return;
        lock (_sync) _rowIndex[key] = configId;
    }

    /// <summary>读一行的真名字。
    /// <para><b>返回值三层含义</b>：<c>null</c> = 这不是语言行（调用方走老路）；
    /// <c>""</c> = 是语言行但什么都查不到（这一行不出声）；
    /// 其它 = 要念的文本（当前正在用的那行带「，当前」）。</para></summary>
    public static string? TryReadName(UUserWidget? row)
    {
        try
        {
            if (row == null || !row.IsValidLowLevel()) return null;

            int idx;
            string source;

            // 表里的登记是一级来源，但**必须验一道**：控件原生指针会被别的下拉页回收复用，
            // 而文字型下拉项（分辨率/显示模式/画质）的 TxtName 一定是显示的、语言行的一定是折叠的。
            // 所以「表里有登记」+「这一行的 TxtName 却显示着」= 这条登记属于已经关掉的那一页，
            // 不能信（否则会把语言名念到分辨率页上）。
            bool remembered = TryLookupRemembered(row, out idx);
            if (remembered && TxtNameVisible(row))
            {
                remembered = false;
                idx = -1;
            }

            if (remembered)
            {
                source = "表";
            }
            else if (!IsImageModeRow(row))
            {
                // 不是图片模式行（分辨率 / 显示模式 / 画质等文字型下拉项）→ 交给老路，一字不改
                return null;
            }
            else if (TrySiblingIndex(row, out idx))
            {
                source = "兄弟次序";
                if (!_loggedNoRegistry)
                {
                    _loggedNoRegistry = true;
                    A11yLog.Info($"[语言列表] 这一行在登记表里没找到（表里 {RegisteredCount} 条）→ 已退回按兄弟次序排行号");
                }
            }
            else
            {
                if (!_loggedNoIndex)
                {
                    _loggedNoIndex = true;
                    A11yLog.Warning("[语言列表] 行号两级兜底都失败（登记表 / 兄弟次序）→ 这一行不念");
                }
                return string.Empty;
            }

            var list = SafeCultureList();
            var count = list?.Count ?? 0;

            // 语言表里存的「名字」其实是本地化 key（实机日志实锤 2026-12-09：
            // FUStUIWordDesc.759.Content … 774.Content），得自己解析成能念的显示名。
            var (name, nameFrom) = ResolveName(list, idx);
            if (string.IsNullOrEmpty(name))
            {
                name = $"第{idx + 1}项";
                nameFrom = "序号";
            }

            bool isCurrent = IsCurrent(idx);
            var text = isCurrent ? name + "，当前" : name;

            var culture = (list != null && idx >= 0 && idx < count) ? list[idx].Culture : "?";
            var raw = (list != null && idx >= 0 && idx < count) ? list[idx].CultureName : "?";
            A11yLog.Info($"[语言列表] 行 {idx + 1}/{count} culture={culture} 名字={name} 名字来源={nameFrom}"
                         + $" 行号来源={source} key={raw}" + (isCurrent ? " 当前=是" : ""));
            return text;
        }
        catch (Exception ex)
        {
            // 朗读辅助绝不能把 UI 弄挂：异常就当"不认识这一行"，交给老路（最坏也就是回到改之前的样子）
            A11yLog.Warning($"[语言列表] 读这一行异常（退回老路）: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // ── 名字解析 ────────────────────────────────────────────────────────────

    /// <summary>把语言表里的 <c>CultureName</c> 变成能念的名字。
    ///
    /// <para><b>为什么不能直接念</b>（实机日志实锤 2026-12-09）：游戏存进去的是<b>本地化 key</b>，
    /// 形如 <c>FUStUIWordDesc.759.Content</c>（759＝简体中文、764＝日本語…）。直接念就是
    /// "FUStUIWordDesc 七百六十四点 Content"，一个词都听不懂。</para>
    ///
    /// <para><b>四级候选逐个试</b>，取第一个"不像 key"的：① 原文（万一是纯文本）→ ②
    /// <c>ToFText</c>（游戏自己的 key→文案解析，mod 全仓用这条）→ ③ 从 key 里抠出 UIWord 号再问
    /// <c>GetUIWordDescFText</c> → ④ 配置模板表 <c>GetItemWord</c>。全失败就交回调用方念「第 N 项」，
    /// 并把所有候选写进日志（下次一眼看出该换哪条）。</para></summary>
    static (string? name, string from) ResolveName(List<B1UI.GSUI.CultureInfo>? list, int idx)
    {
        var tried = new List<string>(6);
        string? raw = (list != null && idx >= 0 && idx < list.Count) ? list[idx].CultureName : null;

        if (!string.IsNullOrEmpty(raw))
        {
            raw = raw!.Trim();
            if (!B1WidgetResolvers.LooksLikeLocKey(raw)) return (raw, "原文");
            tried.Add($"原文={raw}");

            var byText = SafeToFText(raw);
            if (LooksLikeName(byText)) return (byText, "ToFText");
            tried.Add($"ToFText={byText}");

            var wordId = ParseWordId(raw);
            if (wordId > 0)
            {
                var byWord = SafeUiWordText(wordId);
                if (LooksLikeName(byWord)) return (byWord, $"UIWord{wordId}");
                tried.Add($"UIWord{wordId}={byWord}");
            }
        }

        var byItem = SafeItemWord(idx);
        if (LooksLikeName(byItem)) return (byItem, "配置模板表");
        tried.Add($"配置模板表={byItem}");

        A11yLog.Warning($"[语言列表] 第 {idx + 1} 行的名字解析不出来（候选：{string.Join(" / ", tried)}）");
        return (null, "解析失败");
    }

    /// <summary>像不像一个能念的名字：非空、且不是本地化 key 的形状。</summary>
    static bool LooksLikeName(string? s)
        => !string.IsNullOrEmpty(s) && !B1WidgetResolvers.LooksLikeLocKey(s);

    /// <summary>key → 游戏自己的文案（<c>"FUStUIWordDesc.759.Content".ToFText()</c>）。
    /// mod 里所有"protobuf 存的是 key"的地方都走这条。</summary>
    static string? SafeToFText(string key)
    {
        try
        {
            var s = key.ToFText().ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }
        catch { return null; }
    }

    /// <summary>从 key 里抠 UIWord 号（<c>FUStUIWordDesc.759.Content</c> → 759）。</summary>
    static int ParseWordId(string key)
    {
        try
        {
            foreach (var part in key.Split('.'))
                if (int.TryParse(part, out var v) && v > 0) return v;
        }
        catch { }
        return -1;
    }

    /// <summary>按 UIWord 号取游戏自己的文案（与设置页难度说明同一个出口）。</summary>
    static string? SafeUiWordText(int wordId)
    {
        try
        {
            var s = GSB1UIUtil.GetUIWordDescFText((EUIWordID)wordId)?.ToString();
            return string.IsNullOrWhiteSpace(s) ? null : s!.Trim();
        }
        catch { return null; }
    }

    // ── 行号来源 ────────────────────────────────────────────────────────────

    /// <summary>一级：建行时记下的表（键＝按钮原生指针）。</summary>
    static bool TryLookupRemembered(UUserWidget row, out int idx)
    {
        idx = -1;
        try
        {
            if (row is not BUI_Button btn) return false;
            var key = btn.Address.ToInt64();
            if (key == 0) return false;
            lock (_sync) return _rowIndex.TryGetValue(key, out idx);
        }
        catch { return false; }
    }

    /// <summary>二级：数同一个父容器下 <c>BI_ModeBtnItem_C</c> 兄弟的次序（列表就是按顺序建的行）。
    /// 行若被塞进单孩子的容器里，就往上再爬一层（最多三层）。</summary>
    static bool TrySiblingIndex(UUserWidget row, out int idx)
    {
        idx = -1;
        try
        {
            UWidget? node = row;
            for (int hop = 0; hop < 3 && node != null; hop++)
            {
                var parent = node.GetParent();
                if (parent == null) break;
                int count = parent.GetChildrenCount();
                if (count > 1)
                {
                    int pos = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var child = parent.GetChildAt(i) as UUserWidget;
                        if (child == null) continue;
                        if (ReferenceEquals(child, node)) { idx = pos; return true; }
                        if (IsRowClass(child)) pos++;
                    }
                    // 这一层的孩子里没找到自己（理论上不会）→ 不往上爬了
                    break;
                }
                node = parent;
            }
        }
        catch { }
        return false;
    }

    /// <summary>是不是图片模式行：<c>TxtName</c> 被折叠（游戏那句 <c>SetVisibility(1)</c>）＋
    /// <c>ImgIcon</c> 在显示。这正是 <c>VIModeBtnItem.InitDataStore</c> 里 <c>IsImage == true</c>
    /// 那条分支留下的痕迹。</summary>
    static bool IsImageModeRow(UUserWidget row)
    {
        try
        {
            var img = GSUIUtil.FindChildWidget(row, "ImgIcon");
            if (img == null || !img.IsValidLowLevel()) return false;
            if (IsHidden(img)) return false;
            return !TxtNameVisible(row);
        }
        catch { return false; }
    }

    /// <summary>这一行的 <c>TxtName</c> 是不是正显示着（＝文字型下拉项）。图片模式的行走
    /// <c>SetVisibility(1)</c>＝Collapsed，所以它恒为假；文字型的行恒为真。</summary>
    static bool TxtNameVisible(UUserWidget row)
    {
        try
        {
            var txt = GSUIUtil.FindChildWidget(row, "TxtName");
            return txt != null && txt.IsValidLowLevel() && !IsHidden(txt);
        }
        catch { return false; }
    }

    // ── 数据 ────────────────────────────────────────────────────────────────

    /// <summary><c>MenuListTemplateFunc</c> 这个类是 internal，编译期引用不到，只能反射拿。</summary>
    static System.Reflection.MethodInfo? _getCultureList;
    static bool _warnedNoCultureApi;

    /// <summary>游戏自己的语言表（玩家版 15 项）。两条来路，都是游戏内存里的同一份数据：
    /// ① 游戏已缓存的那份（<c>GSUIConfigTemplateList.SettingCultureInfoList[Localization]</c>，public 字段）；
    /// ② 现问 <c>MenuListTemplateFunc.GetCultureList()</c>（internal → 反射）。
    /// 不自己缓存名字，是为了永远跟游戏的最新表一致（游戏加语言自动跟上）。</summary>
    static List<B1UI.GSUI.CultureInfo>? SafeCultureList()
    {
        try
        {
            var dict = GSUIConfigTemplateList.SettingCultureInfoList;
            if (dict != null
                && dict.TryGetValue((ResB1.UISettingConfigType)LocalizationSettingType, out var cached)
                && cached != null && cached.Count > 0)
                return cached;
        }
        catch { }

        try
        {
            if (_getCultureList == null)
            {
                var t = GameType("B1UI.GSUI.MenuListTemplateFunc");
                if (t != null) _getCultureList = AccessTools.Method(t, "GetCultureList");
                if (_getCultureList == null && !_warnedNoCultureApi)
                {
                    _warnedNoCultureApi = true;
                    A11yLog.Warning("[语言列表] 反射拿不到 MenuListTemplateFunc.GetCultureList → 名字只能靠 GetItemWord 兜底");
                }
            }
            if (_getCultureList == null) return null;
            return _getCultureList.Invoke(null, null) as List<B1UI.GSUI.CultureInfo>;
        }
        catch (Exception ex)
        {
            if (!_warnedNoCultureApi)
            {
                _warnedNoCultureApi = true;
                A11yLog.Warning($"[语言列表] GetCultureList() 反射调用异常: {ex.GetType().Name}: {ex.Message}");
            }
            return null;
        }
    }

    /// <summary>名字兜底：走游戏配置模板表（内部查 <c>SettingCultureInfoList[Localization]</c>）。</summary>
    static string? SafeItemWord(int idx)
    {
        try
        {
            var s = GSUIConfigTemplateList.GetItemWord(
                (ResB1.UISettingConfigType)LocalizationSettingType, idx);
            return string.IsNullOrEmpty(s) ? null : s;
        }
        catch { return null; }
    }

    /// <summary>这一行是不是当前正在用的语言（<c>DSSetting.ConfigData</c> 里的
    /// <c>CurSelectedItem.ConfigId</c>，游戏自己的 <c>GSUISettingFunUtil.GetSettingUIValue</c>）。</summary>
    static bool IsCurrent(int idx)
    {
        try
        {
            return GSUISettingFunUtil.GetSettingUIValue(
                (ResB1.UISettingConfigType)LocalizationSettingType) == idx;
        }
        catch { return false; }
    }

    // ── 小工具 ──────────────────────────────────────────────────────────────

    /// <summary>按全名找游戏类型（库里有几个类是 internal，编译期写不出来）。
    /// 供本类和 <c>A11yMod/Patches/VIModeBtnItemInit.cs</c> 共用。</summary>
    internal static Type? GameType(string typeName)
    {
        try
        {
            var t = typeof(GSUIPage).Assembly.GetType(typeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(typeName); } catch { }
        return null;
    }

    static bool IsRowClass(UUserWidget w)
    {
        try { return WkUtils.GetClassName(w).StartsWith(RowClassPrefix, StringComparison.Ordinal); }
        catch { return false; }
    }

    static bool IsHidden(UWidget w)
    {
        try
        {
            var v = w.GetVisibility();
            return v == ESlateVisibility.Collapsed || v == ESlateVisibility.Hidden;
        }
        catch { return false; }
    }
}
