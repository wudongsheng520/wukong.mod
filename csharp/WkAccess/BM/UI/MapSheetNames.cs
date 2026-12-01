using System.Collections;
using System.Collections.Generic;

namespace WkAccess.BM.UI;

/// <summary>
/// 「这一张图是哪儿」——给行旅图的每张<b>小地图</b>（图幅 / <c>MapSprite</c>）算一个名字。
///
/// <para><b>为什么不能直接读游戏</b>：<c>MapSpriteConfigDesc</c> 只有
/// <c>Id / MapAtlasId / ChapterId / Scale / Offset</c>，<b>没有名字字段</b>
/// （反编译 <c>B1UI_GSE.Script.dll</c> ＋ 运行期导出 <c>map-names-dump.txt</c> 两边都对过）。
/// 游戏屏幕上唯一的文字是图集名（<c>TxtNameList</c>，同一章节里的几张小地图会重名：
/// 盘丝岭的 4001/4002/4003 全叫「盘丝岭」），所以"小地图叫什么"只能从<b>区域表</b>反推。</para>
///
/// <para><b>怎么反推</b>：<c>GameDBRuntime.MapSpriteAreaDescDict</c>（键＝<c>图幅*1000+区域</c>）
/// 里每张图幅都挂着一串区域，每个区域指向一个庙区
/// （<c>MapAreaConfigDesc.RebirthPointAreaId</c> → <c>FUStRebirthAreaDesc.Name</c>）。
/// 取<b>这张图幅里出现最多的那个庙区名</b>当图幅名——实测正好就是玩家嘴里的叫法：
/// <c>401→兰喜村、402/403/404→盘丝洞、405→黄花观、406→隐·紫云山、301→雪山径、
/// 302~306→浮屠界、307→苦海</c> 等，共 23 张图幅；覆盖 3 个以上庙区的"整章总览图"不算名字，
/// 由调用方退回图集名——判据见 <see cref="Compute"/>)。</para>
///
/// <para><b>与游戏自己的一致性</b>：<c>UIMap.OnChangeSelectedAreaId</c> 给 <c>TxtNameArea</c>
/// 写的就是同一列（<c>FUStRebirthAreaDesc.Name</c> → <c>GSLocalization.ToFText</c>），
/// 所以这里产出的名字与页面上"光标所指区域"是同一套词，不另造一套。</para>
///
/// <para><b>开销</b>：只在"某张图幅第一次被念到"时算一次，之后走 <see cref="_cache"/>；
/// 不建任何定时任务、不碰 UI 线程（调用点都在游戏线程的补丁回调里）。</para>
/// </summary>
internal static class MapSheetNames
{
    /// <summary>图幅 id → 名字（算过就留，空串也留＝"这张算不出名字"）。</summary>
    static readonly Dictionary<int, string> _cache = new();

    /// <summary><c>GameDBRuntime.MapSpriteAreaDescDict</c> 的句柄（静态字段，载入后一直是同一个字典）。</summary>
    static IDictionary? _areaDict;

    /// <summary>图幅 id → 名字；算不出来返回空串（调用方退回图集名）。</summary>
    public static string For(int spriteId)
    {
        if (spriteId <= 0) return "";
        if (_cache.TryGetValue(spriteId, out var cached)) return cached;

        string name;
        try { name = Compute(spriteId); }
        catch { name = ""; }
        _cache[spriteId] = name;
        return name;
    }

    /// <summary>区域表（开发工具 <c>MapNamesDumpOnce</c> 也用它，别再各自反射一遍）。</summary>
    internal static IDictionary? AreaDict()
    {
        if (_areaDict != null) return _areaDict;
        const System.Reflection.BindingFlags F =
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        try { _areaDict = typeof(GameDBRuntime).GetField("MapSpriteAreaDescDict", F)?.GetValue(null) as IDictionary; }
        catch { _areaDict = null; }
        return _areaDict;
    }

    /// <summary>某个区域配置指向的庙区 id（<c>RebirthPointAreaId</c>），读不到返回 -1。</summary>
    internal static int RebirthIdOf(object? areaConfig)
    {
        try
        {
            var p = areaConfig?.GetType().GetProperty("RebirthPointAreaId");
            return p?.GetValue(areaConfig) is int id ? id : -1;
        }
        catch { return -1; }
    }

    /// <summary>庙区 id → 本地化名字（与 <c>TxtNameArea</c> 同源）。</summary>
    internal static string RebirthNameOf(int rebirthId)
    {
        if (rebirthId <= 0) return "";
        try { return Localize(GameDBRuntime.GetFUStRebirthAreaDesc(rebirthId)?.Name); }
        catch { return ""; }
    }

    /// <summary>游戏自己的本地化入口（<c>GSLocalization.ToFText(原文, false)</c>）。</summary>
    internal static string Localize(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        try { return b1.Localization.GSLocalization.ToFText(raw, false).ToString() ?? ""; }
        catch { return ""; }
    }

    /// <summary>数这一张图幅里各庙区出现多少次。
    ///
    /// <para><b>为什么"覆盖 ≥3 个庙区"就返回空串</b>：那种图幅不是"某个地方"的小地图，而是
    /// 整章的总览图（实测 101＝苍狼林+翠竹林+黑风洞＝黑风山、201＝沙门村+挟魂崖+黄风阵+卧虎寺＝黄风岭、
    /// 308＝苦海+极乐谷+小雷音寺、501、601 都是这种），拿其中某个庙区的名字当整张图的名字反而误导。
    /// 返回空串让调用方退回图集名（＝章节名，正是玩家对这种图的叫法）。
    /// 1～2 个庙区的图幅则取出现最多的那个（实测 502＝丹灶谷 8 个区域 + 火光地 1 个 → 丹灶谷）。</para></summary>
    static string Compute(int spriteId)
    {
        var dict = AreaDict();
        if (dict == null) return "";

        var counts = new Dictionary<int, int>();
        foreach (DictionaryEntry e in dict)
        {
            int key;
            try { key = System.Convert.ToInt32(e.Key); } catch { continue; }
            if (key / 1000 != spriteId) continue;      // 键 = 图幅*1000 + 区域 id（GameDBRuntime.GetSpriteAreaKey 实锤）

            int rebirthId = RebirthIdOf(e.Value);
            if (rebirthId <= 0) continue;
            counts.TryGetValue(rebirthId, out int n);
            counts[rebirthId] = n + 1;
        }
        if (counts.Count == 0 || counts.Count >= 3) return "";

        // 出现最多者胜；票数相同取小 id（同一图幅里庙区基本不会打平，这里只是为了结果稳定）
        int best = -1, bestCount = -1;
        foreach (var kv in counts)
        {
            if (kv.Value > bestCount || (kv.Value == bestCount && kv.Key < best))
            {
                best = kv.Key;
                bestCount = kv.Value;
            }
        }
        return best > 0 ? RebirthNameOf(best) : "";
    }
}
