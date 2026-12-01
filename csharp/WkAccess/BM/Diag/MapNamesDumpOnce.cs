#if !WKA_STABLE
using System;
using System.Collections;
using System.IO;
using System.Text;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.BM.Diag;

/// <summary>
/// 一次性导出「行旅图」的地图名数据（开发工具，2026-12-02，用户原话「去查名字吧」）。
///
/// <para><b>为什么需要它</b>：行旅图里"同一图集下的小地图"（实测盘丝岭有 4 张、小西天 5 张……
/// 切图时 <c>WorkingMapSprite</c> 在 401/405/406 之间跳）在 UI 上<b>只有图集名</b>
/// （<c>TxtNameList</c> ＝ <c>MapAtlasConfigDesc.AtlasName</c>），图幅本身在
/// <c>MapSpriteConfigDesc</c> 里<b>没有名字字段</b>（只有 Id/MapAtlasId/ChapterId/Scale/Offset）。
/// 要念出"盘丝洞 / 黄花观"这种小地图名，只能从<b>区域表</b>反推：
/// <c>MapAreaConfigDesc</c>（键＝<c>MapSpriteId*1000+AreaId</c>，见 <c>GameDBRuntime.GetSpriteAreaKey</c>）
/// → <c>RebirthPointAreaId</c> → <c>FUStRebirthAreaDesc.Name</c>（游戏自己给
/// <c>TxtNameArea</c> 用的就是这一列，反编译 <c>UIMap.OnChangeSelectedAreaId</c> 实锤）。
/// 这些表在 pak 里（Oodle 压缩，离线读不动），所以让游戏自己跑起来时导出一次。</para>
///
/// <para><b>什么时候跑</b>（默认<b>不跑</b>，见 <see cref="Enabled"/>）：地图页第一次回到台上
/// （<c>MapAtlasPatch.H_Shown</c> → 本类）——
/// 那一拍游戏 DB 一定已经载入（图集/图幅/区域三张表都是画地图用的），不会导出一份空的。
/// 成功一次就 <see cref="_done"/> 锁死，之后开图不再碰它；失败最多重试 <see cref="MaxTries"/> 次。</para>
///
/// <para><b>输出</b>：mod 目录 <c>map-names-dump.txt</c>，四段：图集表、图幅表、区域表（按图幅分组，
/// 每组头一行给出 <see cref="MapSheetNames"/> 反推出的名字）、页签表（看游戏自己有没有给小地图命名）。</para>
///
/// <para>稳定版（<c>-p:Stable=true</c>）不编译本文件。</para>
/// </summary>
internal static class MapNamesDumpOnce
{
    /// <summary>开关：2026-12-02 定案后关掉——名字已经由 <see cref="MapSheetNames"/> 在运行期算出来，
    /// 不需要再往 mod 目录写快照文件（每次进游戏都会覆盖一遍）。要再导出一次（比如出了 DLC 加了新图幅，
    /// 想核对反推结果）就把它改成 true，开一次行旅图即可。
    /// 故意不用 <c>const</c>：常量会让编译器把后面整段判成"无法访问的代码"（CS0162）。</summary>
    static readonly bool Enabled = false;

    const int MaxTries = 3;

    static bool _done;
    static int _tries;

    /// <summary>地图页开过一次就试一遍（幂等：成功即锁死）。</summary>
    public static void TryDump(GSUIPage page, string tag)
    {
        if (!Enabled) return;
        if (_done) return;
        if (_tries >= MaxTries) return;
        _tries++;
        try
        {
            Dump(page, tag);
            _done = true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[地图名导出] 第 {_tries} 次失败（{tag}）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void Dump(GSUIPage page, string tag)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 黑神话：悟空 行旅图 地图名数据（图集 / 图幅 / 区域）");
        sb.AppendLine("# 由 mod 在游戏内一次性导出 @ " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "（触发=" + tag + "）");
        sb.AppendLine();

        // ── 图集表 ──────────────────────────────────────────
        var atlases = GameDBRuntime.GetTBMapAtlasConfigDesc()?.List;
        sb.AppendLine($"## 图集（MapAtlas）共 {atlases?.Count ?? 0} 条");
        if (atlases != null)
            foreach (var a in atlases)
                sb.AppendLine($"  [id={a.Id}] 原始名=[{a.AtlasName}] 本地化=[{Loc(a.AtlasName)}] 本地化Tag={a.LocalizationTag}");
        sb.AppendLine();

        // ── 图幅表 ──────────────────────────────────────────
        var sprites = GameDBRuntime.GetTBMapSpriteConfigDesc()?.List;
        sb.AppendLine($"## 图幅（MapSprite）共 {sprites?.Count ?? 0} 条");
        if (sprites != null)
            foreach (var s in sprites)
                sb.AppendLine($"  [sprite={s.Id}] 图集={s.MapAtlasId} 章节={s.ChapterId}");
        sb.AppendLine();

        // ── 区域表（按图幅分组）────────────────────────────────
        var dict = MapSheetNames.AreaDict();
        sb.AppendLine($"## 区域（MapArea，键=图幅*1000+区域）共 {dict?.Count ?? 0} 条");
        if (dict != null)
        {
            // 先按图幅分组，组内按区域 id 排，读起来才顺
            var bySprite = new System.Collections.Generic.SortedDictionary<int, System.Collections.Generic.List<string>>();
            foreach (DictionaryEntry e in dict)
            {
                int key = Convert.ToInt32(e.Key);
                int sprite = key / 1000, area = key % 1000;
                var cfg = e.Value;
                if (cfg == null) continue;

                string areaName = Prop(cfg, "AreaName") as string ?? "";
                int rebirthId = MapSheetNames.RebirthIdOf(cfg);
                string rebirthName = "";
                try
                {
                    var desc = GameDBRuntime.GetFUStRebirthAreaDesc(rebirthId);
                    rebirthName = desc?.Name ?? "";
                }
                catch { }

                string line = $"    [area={area}] level={Prop(cfg, "LevelId")} 层={Prop(cfg, "MapLayer")}"
                              + $" 区域名=[{areaName}] 本地化=[{Loc(areaName)}]"
                              + $" 庙区={rebirthId} 庙区名=[{rebirthName}] 庙区本地化=[{Loc(rebirthName)}]";
                if (!bySprite.TryGetValue(sprite, out var list)) bySprite[sprite] = list = new System.Collections.Generic.List<string>();
                list.Add(line);
            }
            foreach (var kv in bySprite)
            {
                // 头一行给出 mod 实际会念的名字，方便对着下面的区域明细核对
                sb.AppendLine($"  == sprite {kv.Key} ==  → 反推的名字=[{MapSheetNames.For(kv.Key)}]");
                foreach (var l in kv.Value) sb.AppendLine(l);
            }
        }
        sb.AppendLine();

        // ── 页签（看游戏自己有没有给"小地图"命名）────────────────────
        DumpTabs(sb, page);

        string file = Path.Combine(A11yLog.ModDir, "map-names-dump.txt");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
        A11yLog.Info($"[地图名导出] ✅ 完成：图集 {atlases?.Count ?? 0} / 图幅 {sprites?.Count ?? 0}"
                     + $" / 区域 {dict?.Count ?? 0} → {file}");
    }

    /// <summary>页签结构：<c>TabList</c>（章节）与 <c>SubTabList</c>（图集/图幅）。
    /// 关键是看<b>页签项自己有没有名字</b>（<c>DSTabBase.Name</c> 是 <c>FText</c>）——
    /// 若有，小地图名就不必反推了（2026-12-02 追加，补上"名字到底从哪来"的最后一环）。</summary>
    static void DumpTabs(StringBuilder sb, GSUIPage page)
    {
        sb.AppendLine("## 页签（TabList=章节 / SubTabList=图集或图幅）");
        DumpOneTabList(sb, "TabList", page);
        DumpOneTabList(sb, "SubTabList", page);
    }

    static void DumpOneTabList(StringBuilder sb, string field, GSUIPage page)
    {
        try
        {
            var vi = ReflectCache.FieldValue(page, field);
            if (vi == null) { sb.AppendLine($"  [{field}] 读不到（null）"); return; }
            var ds = ReflectCache.FieldValue(vi, "DataStore");
            if (ds == null) { sb.AppendLine($"  [{field}] DataStore 读不到（null）"); return; }

            sb.AppendLine($"  [{field}] WorkingGroup={BiText(ds, "WorkingGroup")}"
                          + $" ActiveIdx={BiText(ds, "ActiveIdx")}");
            sb.AppendLine($"    ActiveTab: {Describe(BiObj(ds, "ActiveTab"))}");
            sb.AppendLine($"    AimingTab: {Describe(BiObj(ds, "AimingTab"))}");

            if (ReflectCache.FieldValue(ds, "TabDataListDic") is IDictionary dic && dic.Count > 0)
            {
                foreach (DictionaryEntry g in dic)
                {
                    sb.AppendLine($"    组 {g.Key}:");
                    if (g.Value is IEnumerable items)
                        foreach (var it in items) sb.AppendLine("      " + Describe(it));
                }
            }
            else
            {
                sb.AppendLine("    （TabDataListDic 为空，改读 TabDataList）");
                if (ReflectCache.FieldValue(ds, "TabDataList") is IEnumerable flat)
                    foreach (var it in flat) sb.AppendLine("      " + Describe(it));
            }
        }
        catch (Exception ex) { sb.AppendLine($"  [{field}] 读值异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    /// <summary>页签项一行：Id / Param / 名字 / 上锁没。</summary>
    static string Describe(object? item)
    {
        if (item == null) return "(null)";
        return $"id={BiText(item, "Id")} param={BiText(item, "Param")}"
               + $" name=[{BiText(item, "Name")}] lock={BiText(item, "IsLock")}";
    }

    /// <summary>读 <c>GSUIBiProp&lt;T&gt;</c> 的值转字符串（<c>FText</c> 走 <c>ToString</c> 就是文案）。</summary>
    static string BiText(object? owner, string field)
    {
        if (owner == null) return "";
        try
        {
            var v = ReflectCache.BiPropValue(ReflectCache.FieldValue(owner, field));
            return v?.ToString() ?? "";
        }
        catch { return ""; }
    }

    static object? BiObj(object? owner, string field)
    {
        if (owner == null) return null;
        try { return ReflectCache.BiPropValue(ReflectCache.FieldValue(owner, field)); }
        catch { return null; }
    }

    static object? Prop(object o, string name)
    {
        try { return o.GetType().GetProperty(name)?.GetValue(o); }
        catch { return null; }
    }

    /// <summary>游戏自己的本地化入口（<c>GSLocalization.ToFText(原文, false)</c>，与 UI 上显示的一致）。</summary>
    static string Loc(string? raw) => MapSheetNames.Localize(raw);
}
#endif
