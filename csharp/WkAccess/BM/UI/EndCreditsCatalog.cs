using System.Reflection;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>片尾演职表的两份：好结局 = 隐藏结局（EndB），坏结局 = 一周目（EndA）。
/// 对应关系是用户 2026-11-08 拍的板（他打通的是 EndA，叫“坏结局”）。</summary>
public enum EndCreditsEnding
{
    Good,
    Bad,
}

/// <summary>演职表的一段：一个小标题 + 它下面的条目行（可能一条都没有，比如「演 出」这种屏上标注行）。</summary>
public sealed class EndCreditsSection
{
    public string Title = "";
    public List<string> Lines = new();
}

/// <summary>
/// 片尾演职表的“读法”（2026-11-08）：把游戏内存里的 <c>PageData</c> 摊平成「段 + 条目行」。
///
/// <para><b>念的口径（用户 2026-11-08 拍板）</b>：
/// 职位在前、名字在后（<c>制作，游戏科学</c> / <c>孙悟空，林强</c>）；
/// 年份提到那一页最前面单独念（数据里它排在页尾）；英文人名与英文版权行照念；
/// 空页跳过。</para>
///
/// <para><b>段怎么切</b>：每条屏上小标题（<c>LTextMiddle</c>，如「- 中文声音演出 -」）就是一段；
/// 条目归到它后面最近的那个小标题名下。开头那几个「制作/出品」之前没有小标题，单独补一句
/// 「出品与制作」当段名。小标题前后的装饰性短横（<c>- … -</c>）念之前擦掉。</para>
///
/// <para><b>数据从哪来</b>：<c>UIEndCredits.DataHelper</c> 启动时 <c>Preload()</c> 已把
/// EndA / EndB 两份都读进内存（反编译 <c>GSG.cs:1013</c>）；这里优先从它的缓存字典里直接取
/// （反射读私有字段，**不改游戏当前的结局类型**），取不到才 <c>SetEndCreditsType + GetCacheData</c>。
/// 自动报幕那一侧则优先读滚动器上真正在用的那份（<c>Scroll.AllData</c>）。</para>
/// </summary>
public static class EndCreditsCatalog
{
    const string T = "[片尾报幕]";

    static readonly Dictionary<EndCreditsEnding, List<EndCreditsSection>> Cache = new();

    /// <summary>结局 → 游戏那套枚举。</summary>
    static EEndCreditsType TypeOf(EndCreditsEnding ending)
        => ending == EndCreditsEnding.Good ? EEndCreditsType.EndB : EEndCreditsType.EndA;

    /// <summary>结局的中文名（菜单用）。</summary>
    public static string NameOf(EndCreditsEnding ending)
        => ending == EndCreditsEnding.Good ? "好结局" : "坏结局";

    /// <summary>取某一结局的段（有缓存；读不到返回 null）。</summary>
    public static List<EndCreditsSection>? ForEnding(EndCreditsEnding ending)
    {
        if (Cache.TryGetValue(ending, out var cached)) return cached;
        try
        {
            var data = Load(ending);
            if (data == null)
            {
                A11yLog.Warning($"{T} {NameOf(ending)}的演职表读不到（DataHelper 两份缓存都没有）");
                return null;
            }
            var sections = Build(data);
            Cache[ending] = sections;
            A11yLog.Info($"{T} {NameOf(ending)}：{sections.Count} 段，"
                         + $"{sections.Sum(s => s.Lines.Count)} 条，共 {data.PageList.Count} 页");
            return sections;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"{T} 读{NameOf(ending)}演职表异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>自动报幕用：读“页 71 此刻真正在放的那份”（滚动器的 <c>AllData</c>）。
    /// 读不到返回 null（调用方下一拍再试）。</summary>
    public static List<EndCreditsSection>? FromRuntimePage(GSUIPage page)
    {
        try
        {
            PageData? data = null;
            if (page.GetRootBUIWidget() is BUI_EndCreditsScroll scroll) data = AllDataOf(scroll);
            if (!IsUsable(data)) data = RuntimeCacheData();
            if (!IsUsable(data)) return null;
            var ready = data!;
            var sections = Build(ready);
            A11yLog.Info($"{T} 运行时那份：{sections.Count} 段，"
                         + $"{sections.Sum(s => s.Lines.Count)} 条，共 {ready.PageList.Count} 页");
            return sections;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 读运行时演职表异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // ── 取数据 ──────────────────────────────────────────────────────

    static PageData? Load(EndCreditsEnding ending)
    {
        var type = TypeOf(ending);
        var helper = UIEndCredits.DataHelper;

        // ① 缓存字典（游戏只在“进结局关”时 Preload；平时这里是空的，所以不够就先补一次）
        var map = CacheMapOf(helper);
        if (map == null || !IsUsable(map, type))
        {
            try
            {
                A11yLog.Info($"{T} 演职表缓存不全，先按游戏自己的 Preload 读一遍两份表");
                helper.Preload();
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"{T} Preload 失败: {ex.GetType().Name}: {ex.Message}");
            }
            map = CacheMapOf(helper);
        }
        if (map != null && map.TryGetValue(type, out var cached) && IsUsable(cached))
            return cached;

        // ② 兜底：切成这一份再取（GetCacheData 会去读 Content 下的 .data）
        helper.SetEndCreditsType(type);
        var data = helper.GetCacheData();
        return IsUsable(data) ? data : null;
    }

    /// <summary>这份数据像不像真的：至少两页（读失败时游戏会塞一页空表当“有效”结果）。</summary>
    static bool IsUsable(PageData? data)
        => data != null && data.PageList != null && data.PageList.Count > 1;

    static bool IsUsable(Dictionary<EEndCreditsType, PageData> map, EEndCreditsType type)
        => map.TryGetValue(type, out var d) && IsUsable(d);

    static PageData? RuntimeCacheData()
    {
        try { return UIEndCredits.DataHelper.GetCacheData(); }
        catch { return null; }
    }

    /// <summary><c>EndCreditsDataHelper.CacheDataMap</c>（私有字典：类型 → PageData）。</summary>
    static Dictionary<EEndCreditsType, PageData>? CacheMapOf(EndCreditsDataHelper helper)
    {
        try
        {
            var f = typeof(EndCreditsDataHelper).GetField("CacheDataMap", BindingFlags.Instance | BindingFlags.NonPublic);
            return f?.GetValue(helper) as Dictionary<EEndCreditsType, PageData>;
        }
        catch { return null; }
    }

    /// <summary><c>BUI_EndCreditsScroll.AllData</c>（私有字段）：滚动器真正在滚的那份。</summary>
    static PageData? AllDataOf(BUI_EndCreditsScroll scroll)
    {
        try
        {
            var f = typeof(BUI_EndCreditsScroll).GetField("AllData", BindingFlags.Instance | BindingFlags.NonPublic);
            return f?.GetValue(scroll) as PageData;
        }
        catch { return null; }
    }

    // ── 摊平 ────────────────────────────────────────────────────────

    /// <summary>PageData → 段。公开给自检/调试用。</summary>
    public static List<EndCreditsSection> Build(PageData data)
    {
        var sections = new List<EndCreditsSection>();
        EndCreditsSection? cur = null;

        void Add(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            if (cur == null)
            {
                // 开头那几条「制作/出品」之前没有小标题：补一个段名，菜单里才有的念
                cur = new EndCreditsSection { Title = "出品与制作" };
                sections.Add(cur);
            }
            cur.Lines.Add(line.Trim());
        }

        void StartSection(string title)
        {
            cur = new EndCreditsSection { Title = CleanTitle(title) };
            sections.Add(cur);
        }

        var items = new List<(string Name, string Content)>();
        foreach (var page in data.PageList)
        {
            if (page == null) continue;
            items.Clear();
            Collect(page, items);
            if (items.Count == 0) continue;

            // 年份在这一页的页尾（数据顺序），念的时候提到页首
            string? year = null;
            foreach (var it in items)
            {
                if (it.Name == "TxtPosition" && IsYear(it.Content)) { year = it.Content.Trim(); break; }
            }
            if (!string.IsNullOrEmpty(year)) Add(year!);

            string? pendingName = null;
            foreach (var it in items)
            {
                if (it.Name == "LTextMiddle")
                {
                    if (pendingName != null) { Add(pendingName); pendingName = null; }
                    StartSection(it.Content);
                    continue;
                }
                if (it.Name == "TxtPosition" && IsYear(it.Content)) continue;   // 已提前念过

                if (it.Name == "TxtName")
                {
                    if (pendingName != null) Add(pendingName);
                    pendingName = it.Content;
                    continue;
                }
                if (it.Name == "TxtPosition")
                {
                    if (pendingName != null) { Add($"{it.Content}，{pendingName}"); pendingName = null; }
                    else Add(it.Content);
                    continue;
                }
                // ImageAnim 之类的非文字节点：跳过
            }
            if (pendingName != null) { Add(pendingName); pendingName = null; }
        }

        return sections;
    }

    /// <summary>把一页的文字按树序摊平（<c>TxtName</c> 人名、<c>TxtPosition</c> 职位/年份、<c>LTextMiddle</c> 屏上小标题）。</summary>
    static void Collect(EndCreditsData? node, List<(string Name, string Content)> outp)
    {
        if (node == null) return;
        if (node is EndCreditsWidgetData w)
        {
            if (!string.IsNullOrEmpty(w.Content)) outp.Add((w.WidgetName ?? "?", w.Content));
            return;
        }
        if (node is EndCreditsItemData item && item.Childs != null)
        {
            foreach (var c in item.Childs) Collect(c, outp);
        }
    }

    /// <summary>年份标记（2018年 … 2024年）。</summary>
    static bool IsYear(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        s = s.Trim();
        return s.Length == 5 && s.EndsWith("年", StringComparison.Ordinal)
               && s[0] >= '1' && s[0] <= '9'
               && s[1] >= '0' && s[1] <= '9'
               && s[2] >= '0' && s[2] <= '9'
               && s[3] >= '0' && s[3] <= '9';
    }

    /// <summary>小标题的装饰性短横/破折号两边擦掉（屏上是「- 中文声音演出 -」这种排版）。</summary>
    static string CleanTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "";
        var s = title!.Trim();
        s = s.Trim('-', '—', '–', '·', ' ').Trim();
        return s;
    }
}
