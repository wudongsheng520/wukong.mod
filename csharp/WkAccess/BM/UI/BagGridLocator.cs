namespace WkAccess.BM.UI;

/// <summary>
/// 行囊页（BagMain）网格定位 — 当前聚焦格子是列表里第几个。
/// 通用版 LocateFocusedIn 供葫芦/酒升阶、泡制页复用（2026-08-29）。
/// 布局：物品区 4 列 × 4 行 = 16 格（2026-08-27 用户肉眼实锤）。
///
/// 正确索引来源（2026-08-27 反编译实锤，替换旧的 ItemList 匹配 + NoneItemIdx 方案）：
/// 行囊网格是 GSTileView 虚拟化列表，网格顺序由 VIItemPanel.BuildItemList 现算——
/// 把 ItemPanelDS.ItemList（按分类分组的 List&lt;List&lt;DSRoleItem&gt;&gt;）拍平，按
/// TileView.GetColumnNum() 列数对齐补空格（GetNoneItem，ItemId=0 的空 DSRoleItem），
/// 最终 BP_SetListItems。因此"聚焦格子在第几格"的权威答案就是游戏自己导航用的
/// TileView.GetIndexForItem(条目对象)，再按列数求行/列。物品格和空格子都在同一列表里，
/// 该索引对两者都成立。
///
/// 旧方案两个误判已证伪：
/// - ItemList 是"按分类分组"的嵌套列表（首个分组可为空占位），不是 16 格网格，
///   外层索引 ≠ 网格索引（首子列表空占位导致偏 1，元素数与物品数对不上）。
/// - NoneItemIdx 是 DSItemPanel 的 private 分配游标（GetNoneItem 每取一个空格自增 1），
///   与聚焦位置无关——恒 14 只代表"已分配了 14 个空占位对象"，不是"当前聚焦空格子索引"。
/// </summary>
public static class BagGridLocator
{
    /// <summary>行囊物品区每行格子数（GetColumnNum 取不到时的兜底值，用户肉眼实锤 4 列）</summary>
    public const int DefaultColumns = 4;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    // FlattenHierarchy：USharp 包装类的方法/字段常声明在基类，GetMethod/GetField 默认不搜基类
    // （2026-08-27 GetCachedGeometry/GetAbsolutePosition 反射失败的根因）。
    static readonly System.Reflection.BindingFlags _flagsFlat = _flags | System.Reflection.BindingFlags.FlattenHierarchy;

    /// <summary>当前聚焦格子的行/列/每行列数（均 1 起；定位不到返回 null）</summary>
    public static (int Row, int Col, int Cols)? LocateFocused(UUserWidget w)
    {
        var idx = GetFocusedGridIndex(w, "DSBagMain");
        if (idx == null || idx < 0) return null;
        var cols = GetColumnCount(w, "DSBagMain");
        if (cols <= 0) cols = DefaultColumns;
        return (idx.Value / cols + 1, idx.Value % cols + 1, cols);
    }

    /// <summary>通用版行列定位（2026-08-29 葫芦/酒升阶、泡制页适配）：
    /// 按"页面持有的 DataStore 类型名"认领页面，其余与行囊同款
    /// （GSTileView.GetIndexForItem(CurEntryItemObj) 权威索引 + GetColumnNum 列数）。</summary>
    public static (int Row, int Col, int Cols)? LocateFocusedIn(UUserWidget w, params string[] pageDsTypes)
    {
        var idx = GetFocusedGridIndex(w, pageDsTypes);
        if (idx == null || idx < 0) return null;
        var cols = GetColumnCount(w, pageDsTypes);
        if (cols <= 0) cols = DefaultColumns;
        return (idx.Value / cols + 1, idx.Value % cols + 1, cols);
    }

    /// <summary>
    /// 行列尾缀（含前导"，"）："，1行2格，共4格"。定位不到返回 null，调用方直接不加。
    /// 2026-09-29 加，给"格子类名未知、只能按页面判定"的页面用（如炼精=精魂强化页
    /// UISoulSkillStrength，格子由 BP 生成、类名不在 C# 侧）——聚焦链路统一在拿到文本后补尾缀。
    /// 复用同一套权威索引（TileView.GetIndexForItem + GetColumnNum），
    /// 与行囊/商店/泡制/种植页的"X行Y格，共Z格"逐字一致。
    /// </summary>
    public static string? CellPosSuffix(UUserWidget w, params string[] pageDsTypes)
    {
        var loc = LocateFocusedIn(w, pageDsTypes);
        return loc == null ? null : $"，{loc.Value.Row}行{loc.Value.Col}格，共{loc.Value.Cols}格";
    }

    /// <summary>当前聚焦格子的 0 起网格索引：TileView.GetIndexForItem(条目对象)。
    /// 取不到返回 null（调用方回退为只报名字/空，不报错误行列）。</summary>
    static int? GetFocusedGridIndex(UUserWidget w, params string[] pageDsTypes)
    {
        try
        {
            var tv = FindTileView(w, pageDsTypes);
            if (tv == null) return null;
            var entry = GetEntryObj(w);
            if (entry == null) return null;
            var idx = CallIntMethod(tv, "GetIndexForItem", new object[] { entry });
            return idx.HasValue && idx.Value >= 0 ? idx : null;
        }
        catch { }
        return null;
    }

    /// <summary>行囊物品区每行列数（TileView.GetColumnNum，取不到返回 0）。</summary>
    static int GetColumnCount(UUserWidget w, params string[] pageDsTypes)
    {
        try
        {
            var tv = FindTileView(w, pageDsTypes);
            return tv == null ? 0 : (CallIntMethod(tv, "GetColumnNum", null) ?? 0);
        }
        catch { }
        return 0;
    }

    /// <summary>聚焦格子控件上的列表条目对象（CurEntryItemObj，UserObjectListEntryParams，
    /// TileView.GetIndexForItem 需要的正是这个 UObject，而非其 DataStore）。</summary>
    static object? GetEntryObj(UUserWidget w)
    {
        try
        {
            return w.GetType().GetField("CurEntryItemObj", _flagsFlat)?.GetValue(w);
        }
        catch { }
        return null;
    }

    /// <summary>
    /// 找到持有指定 DataStore 类型的页面的 TileView（BI_TileView）。
    /// 只在该页面里找 TileView 字段——避免 GetAllShowingPage 返回的其它页面
    /// （装备商店/炼丹/泡制等）里的 TileView 被误匹配；行囊页传 "DSBagMain"，
    /// 葫芦/酒升阶传 "DSHuluStrength"/"DSWineStrength"，泡制页传 "DSSoakingMain"。
    /// </summary>
    static object? FindTileView(UUserWidget w, params string[] pageDsTypes)
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages == null) return null;
            foreach (var pg in pages)
            {
                if (pg == null) continue;
                if (!PageHasAnyDataStore(pg, pageDsTypes)) continue;
                foreach (var f in pg.GetType().GetFields(_flags))
                {
                    object? v = null;
                    try { v = f.GetValue(pg); } catch { continue; }
                    if (v == null) continue;
                    if (v.GetType().Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) >= 0)
                        return v;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>页面是否持有任一指定类型的 DataStore 字段（匹配字段值的运行时类型名）。</summary>
    static bool PageHasAnyDataStore(object pg, params string[] dsTypeNames)
    {
        if (dsTypeNames == null || dsTypeNames.Length == 0) return false;
        try
        {
            foreach (var f in pg.GetType().GetFields(_flags))
            {
                object? v = null;
                try { v = f.GetValue(pg); } catch { continue; }
                if (v != null && dsTypeNames.Contains(v.GetType().Name)) return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>按名称+参数个数反射调用实例方法并返回 int（USharp 包装：逐个方法匹配，
    /// 参数类型不符的调用会抛 ArgumentException，跳过继续；GetMethod 不传类型可避开重载歧义）。</summary>
    static int? CallIntMethod(object obj, string name, object[]? args)
    {
        try
        {
            foreach (var m in obj.GetType().GetMethods(_flagsFlat))
            {
                if (m.Name != name) continue;
                if (m.GetParameters().Length != (args?.Length ?? 0)) continue;
                object? r;
                try { r = m.Invoke(obj, args); }
                catch (System.ArgumentException) { continue; }
                catch (System.Reflection.TargetInvocationException) { continue; }
                if (r is int i) return i;
                if (r is long l) return (int)l;
                if (r != null) { try { return Convert.ToInt32(r); } catch { } }
            }
        }
        catch { }
        return null;
    }
}
