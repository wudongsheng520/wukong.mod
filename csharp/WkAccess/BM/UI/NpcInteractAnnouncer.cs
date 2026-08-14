using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 申猴 NPC 页面 Y 键详情朗读（2026-08-13 探针实锤）：
/// - UIHuluStrength (ID=75) 葫芦升阶 / UIWineStrength (ID=76) 酒品升阶：
///   格子 BI_GearItem_Forge_C，详情 BI_HuluDetail_C / BI_WineDetail_C，
///   升阶材料在 DataStore.GourdDetail/WineDetail.CostItemList（反编译实锤）
/// - UISoakingMain (ID=41) 泡制：子视图 DataStore.ShowType（ESoakingShowType：
///   MainPage=0 / MatConfig=1 更换泡制物 / WineConfig=2 更换酒类，2026-08-14 反编译实锤），
///   酒详情面板 BI_WineDetail、材料详情面板 BI_WineMatDetail，仙酿描述 BI_WineDescItem_V2_C，
///   泡酒物槽 BI_MaterialListItem_V2_C
///
/// 2026-08-14 用户需求：申猴菜单/葫芦升阶/酒品升阶/泡制页打开播报全部移除
/// （首聚焦自然出声），本类仅剩 Y 键详情。
/// </summary>
public static class NpcInteractAnnouncer
{
    /// <summary>升阶页/泡制页 Y 键详情。
    /// 升阶页（UIHuluStrength/UIWineStrength）：从页面根按字段名直读详情面板文本
    /// （探针 2026-08-13 实锤字段：TxtTier=品质/TxtNameRuby=名字(富文本)/TxtEffectNum=当前饮数/
    /// TxtHuluUpNum=升阶后饮数/TxtHuluDesc=葫芦描述/TxtWineDesc=酒描述）。
    /// 原实现先找 BI_HuluDetail 面板再反射控件树根递归——树根拿不到即整体静默（用户实测
    /// "Y键无描述"），改字段直读不依赖面板定位（2026-08-14）。
    /// 泡制页：无详情面板，读当前仙酿描述项（BI_WineDescItem_V2 前缀，跟随选中更新），
    /// tracker 当前泡酒物兜底。</summary>
    public static string? GetCurrentDetailText()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) return null;
            var cn = top.GetType().Name;
            if (cn == "UISoakingMain") return ReadSoakingDetail(top);
            if (cn != "UIHuluStrength" && cn != "UIWineStrength") return null;
            // 2026-08-14：入口留痕——区分"Y键没触发"（无此日志）与"读了但读不到"
            A11yLog.Info($"[NpcInteractAnnouncer] Y键详情请求: {cn}");

            UWidget? root = null;
            try { root = top.GetRootBUIWidget() as UWidget; }
            catch (Exception ex) { A11yLog.Warning($"[NpcInteractAnnouncer] GetRootBUIWidget 异常: {ex.GetType().Name}: {ex.Message}"); }
            // 2026-08-14 诊断：root 状态留痕——02:02:19 实测"Y键详情请求"后无任何后续日志，
            // 高度怀疑 GetRootBUIWidget 返回 null 静默 return（页面打开轮询同 API 正常，Y键回调偶发）
            A11yLog.Info($"[NpcInteractAnnouncer] Y键详情 root: {(root == null ? "null" : root.GetFName().ToString())}");
            if (root == null) return null;

            // 字段直读（DFS 命中第一个面板：页面 DetailCon 下 BI_HuluDetail 先于
            // BI_WineDetail/BI_RZDDetail，探针 2026-08-13 顺序实锤）
            var name = ReadFieldText(root, "TxtNameRuby");      // 名字（富文本）
            var tier = ReadFieldText(root, "TxtTier");          // 品质
            var effectNum = ReadFieldText(root, "TxtEffectNum");// 当前饮数
            var upNum = ReadFieldText(root, "TxtHuluUpNum");    // 升阶后饮数
            var desc = ReadFieldText(root, "TxtHuluDesc");      // 葫芦描述
            if (string.IsNullOrEmpty(desc)) desc = ReadFieldText(root, "TxtWineDesc");  // 酒描述
            if (cn == "UIWineStrength" && string.IsNullOrEmpty(name))
            {
                // 2026-08-14 酒页兜底：detail.BagWine（GSUIBiProp<DSRoleWine>）→ WineId → 物品表名字
                var wineId = ReadWineIdFromData(top);
                if (wineId > 0)
                {
                    var n2 = BagItemTracker.ResolveItemName(wineId);
                    if (string.IsNullOrEmpty(n2)) n2 = BagItemTracker.ResolveEquipName(wineId);
                    if (!string.IsNullOrEmpty(n2)) name = n2;
                }
            }

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(name)) parts.Add(name!);
            if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);
            if (cn == "UIWineStrength")
            {
                // 酒页（2026-08-14 适配）：名字/品质 → 描述 → 升级效果 → 材料
                // （酒页详情无饮数展示，TxtEffectNum/TxtHuluUpNum 读不到属正常）
                if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
                var upEff = ReadUpgradeEffectText(top);
                if (!string.IsNullOrEmpty(upEff)) parts.Add($"升级效果，{upEff}");
            }
            else
            {
                // 葫芦页：饮数语义化——当前4→升阶后5 读"饮数4，升阶后5"；只读到一个就单报
                if (!string.IsNullOrEmpty(effectNum))
                    parts.Add(!string.IsNullOrEmpty(upNum) && upNum != effectNum
                        ? $"饮数{effectNum}，升阶后{upNum}" : $"饮数{effectNum}");
                else if (!string.IsNullOrEmpty(upNum)) parts.Add($"升阶后饮数{upNum}");
            }
            // 2026-08-14 诊断：字段读取完成轨迹——02:04:38 实测 root 拿到后无任何后续日志，
            // 用逐段日志定位卡点（字段读取 / 材料读取 二选一）
            A11yLog.Info($"[NpcInteractAnnouncer] Y键详情 字段读取完成: name={name ?? "null"} tier={tier ?? "null"} effect={effectNum ?? "null"} up={upNum ?? "null"} desc={desc ?? "null"}");
            // 升阶材料（2026-08-14 六修/酒页适配）：数据层直读优先——葫芦页 GourdDetail /
            // 酒页 WineDetail 的 CostItemList（GSUIBiList 包装）；控件层（面板内 BI_CostItem
            // 条目）已证死路（entry=null，02:13:23），仅作兜底
            var costText = ReadCostTextsFromData(top) ?? ReadCostTexts(root, cn);
            A11yLog.Info($"[NpcInteractAnnouncer] Y键详情 材料读取完成: costText={costText ?? "null"}");
            // 诊断：控件层材料读不出（条目 entry=null，实测 02:13:23）→ dump 页面实例字段，
            // 找材料数据所在（Cost/Item/List/Gourd 等关键字筛选，2026-08-14）
            if (string.IsNullOrEmpty(costText) && Environment.TickCount - _lastPageFieldDiagTick > 10000)
            {
                _lastPageFieldDiagTick = Environment.TickCount;
                try
                {
                    var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                                | System.Reflection.BindingFlags.Instance;
                    var sb = new System.Text.StringBuilder($"[NpcInteractAnnouncer] 页面字段 ({top.GetType().Name}):");
                    foreach (var f in top.GetType().GetFields(flags))
                    {
                        var n = f.Name;
                        if (n.IndexOf("Cost", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Item", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Num", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("List", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Gourd", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Wine", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Forge", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Upgrade", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("DataStore", StringComparison.OrdinalIgnoreCase) >= 0
                            || n.IndexOf("Active", StringComparison.OrdinalIgnoreCase) >= 0)
                            sb.Append(' ').Append(n).Append(':').Append(f.FieldType.Name);
                    }
                    A11yLog.Info(sb.ToString());
                    // 2026-08-14：页面 DataStore（DSHuluStrength 等）字段 dump——
                    // 材料数据大概率在此（实测页面字段 02:15:13：DataStore:DSHuluStrength）
                    var dsField = top.GetType().GetField("DataStore", flags)?.GetValue(top);
                    if (dsField != null)
                    {
                        var sb2 = new System.Text.StringBuilder($"[NpcInteractAnnouncer] 页面DataStore字段 ({dsField.GetType().Name}):");
                        foreach (var f in dsField.GetType().GetFields(flags))
                            sb2.Append(' ').Append(f.Name).Append(':').Append(f.FieldType.Name);
                        foreach (var p in dsField.GetType().GetProperties(flags))
                            sb2.Append(" P:").Append(p.Name).Append(':').Append(p.PropertyType.Name);
                        A11yLog.Info(sb2.ToString());
                        // 2026-08-14：DataStore 顶层无材料字段（实测 02:16:40），
                        // 材料大概率在详情数据对象里——dump GourdDetail/WineDetail + 面板 DS
                        foreach (var sub in cn == "UIWineStrength"
                            ? new[] { "WineDetail", "WineItemPanelDS" }
                            : new[] { "GourdDetail", "HuluItemPanelDS" })
                        {
                            var subV = dsField.GetType().GetField(sub, flags)?.GetValue(dsField);
                            if (subV == null) continue;
                            var sb3 = new System.Text.StringBuilder($"[NpcInteractAnnouncer] {sub}字段 ({subV.GetType().Name}):");
                            foreach (var f in subV.GetType().GetFields(flags))
                                sb3.Append(' ').Append(f.Name).Append(':').Append(f.FieldType.Name);
                            foreach (var p in subV.GetType().GetProperties(flags))
                                sb3.Append(" P:").Append(p.Name).Append(':').Append(p.PropertyType.Name);
                            A11yLog.Info(sb3.ToString());
                        }
                    }
                }
                catch { }
            }
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);
            // 酒页描述已在酒分支先加（描述 → 升级效果 → 材料）；葫芦页保持 材料 → 描述
            if (cn != "UIWineStrength" && !string.IsNullOrEmpty(desc)) parts.Add(desc!);

            if (parts.Count == 0) return null;
            return string.Join("。", parts);
        }
        catch (Exception ex)
        {
            // 2026-08-14：外层异常必须留痕（原静默 return 导致"按Y无后续日志"无法定位）
            A11yLog.Warning($"[NpcInteractAnnouncer] Y键详情异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>升阶效果文本（2026-08-14 酒页新增）：detail.EffectDescList
    /// （GSUIBiProp`1<List`1<DSEffectDesc>>，反编译实锤）→ Value 属性 → 元素
    /// DSEffectDesc.EffectDesc（GSUIBiProp`1<FText>）→ ToString。返回 null = 无/空。</summary>
    static string? ReadUpgradeEffectText(GSUIPage top)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = top.GetType().GetField("DataStore", flags)?.GetValue(top);
            var cn = top.GetType().Name;
            var detail = ds?.GetType().GetField(cn == "UIWineStrength" ? "WineDetail" : "GourdDetail", flags)?.GetValue(ds);
            var eff = detail?.GetType().GetField("EffectDescList", flags)?.GetValue(detail);
            var list = eff?.GetType().GetProperty("Value")?.GetValue(eff);
            if (list is not System.Collections.IEnumerable en) return null;
            var parts = new List<string>();
            foreach (var e in en)
            {
                if (e == null || parts.Count >= 4) break;
                var ed = e.GetType().GetField("EffectDesc", flags)?.GetValue(e);
                var val = ed?.GetType().GetProperty("Value")?.GetValue(ed);
                var s = val?.ToString();
                if (string.IsNullOrEmpty(s) || s == "None") continue;
                var c = CleanRichText(s!);
                if (!string.IsNullOrEmpty(c)) parts.Add(c!);
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>当前酒 ID（2026-08-14 酒页名字兜底）：detail.BagWine
    /// （GSUIBiProp`1<DSRoleWine>）→ WineId 公开属性 / _WineId 私有字段。</summary>
    static int ReadWineIdFromData(GSUIPage top)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = top.GetType().GetField("DataStore", flags)?.GetValue(top);
            var detail = ds?.GetType().GetField("WineDetail", flags)?.GetValue(ds);
            var bagWine = detail?.GetType().GetField("BagWine", flags)?.GetValue(detail);
            var rw = bagWine?.GetType().GetProperty("Value")?.GetValue(bagWine);
            if (rw == null) return 0;
            var p = rw.GetType().GetProperty("WineId");
            if (p?.GetValue(rw) is int id && id > 0) return id;
            var f = rw.GetType().GetField("_WineId", flags);
            var fv = f?.GetValue(rw);
            if (fv != null && fv.GetType().GetProperty("Value")?.GetValue(fv) is int fid && fid > 0) return fid;
            return 0;
        }
        catch { return 0; }
    }

    /// <summary>升阶材料数据层直读（2026-08-14 六修/酒页适配）：葫芦页
    /// DSHuluStrength.GourdDetail / 酒页 DSWineStrength.WineDetail 的 CostItemList
    /// （GSUIBiList 包装；反编译实锤两者都继承 DSUpgradeDetail，材料在其上）。
    /// 元素读 ItemId（→GameDB 名字）+ CostNum 需要数 / OwnNum 持有数 / IsEnough 是否足够；
    /// 元素字段读不出时 dump 元素字段名。返回 null = 无材料。</summary>
    static string? ReadCostTextsFromData(GSUIPage top)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = top.GetType().GetField("DataStore", flags)?.GetValue(top);
            // 2026-08-14 酒页适配：葫芦页 GourdDetail / 酒页 WineDetail
            var detailFieldName = top.GetType().Name == "UIWineStrength" ? "WineDetail" : "GourdDetail";
            var gd = ds?.GetType().GetField(detailFieldName, flags)?.GetValue(ds);
            var costList = gd?.GetType().GetField("CostItemList", flags)?.GetValue(gd);
            var items = EnumerateList(costList).ToList();
            if (items.Count == 0)
            {
                A11yLog.Info($"[NpcInteractAnnouncer] 材料数据层: CostItemList 空（{(gd == null ? detailFieldName + "=null" : "列表空")}）");
                // 诊断 2026-08-14：dump GSUIBiList 包装结构 + LevelSwicher + 等级状态——
                // 列表真空 vs 解包属性不对 vs 数据在别处，一次看清
                if (gd != null && Environment.TickCount - _lastCostDiagTick > 5000)
                {
                    _lastCostDiagTick = Environment.TickCount;
                    try
                    {
                        if (costList != null)
                        {
                            var sb = new System.Text.StringBuilder($"[NpcInteractAnnouncer] 材料容器 ({costList.GetType().Name}):");
                            foreach (var f in costList.GetType().GetFields(flags))
                                sb.Append(' ').Append(f.Name).Append(':').Append(f.FieldType.Name);
                            foreach (var p in costList.GetType().GetProperties(flags))
                                sb.Append(" P:").Append(p.Name).Append(':').Append(p.PropertyType.Name);
                            A11yLog.Info(sb.ToString());
                        }
                        var lv = gd.GetType().GetField("LevelSwicher", flags)?.GetValue(gd);
                        if (lv != null)
                        {
                            var sb2 = new System.Text.StringBuilder($"[NpcInteractAnnouncer] LevelSwicher ({lv.GetType().Name}):");
                            foreach (var f in lv.GetType().GetFields(flags))
                                sb2.Append(' ').Append(f.Name).Append(':').Append(f.FieldType.Name);
                            A11yLog.Info(sb2.ToString());
                        }
                        A11yLog.Info($"[NpcInteractAnnouncer] 材料状态: CurLevel={ReadIntField(gd, "CurLevel")} MaxLevel={ReadIntField(gd, "MaxLevel")} ItemId={ReadIntField(gd, "ItemId")}");
                    }
                    catch { }
                }
                return null;
            }
            A11yLog.Info($"[NpcInteractAnnouncer] 材料数据层: CostItemList {items.Count} 项, 元素={items[0].GetType().Name}");

            var parts = new List<string>();
            foreach (var e in items)
            {
                if (parts.Count >= 8) break;
                int id = ReadIntField(e, "ItemId");
                if (id <= 0) id = ReadIntField(e, "_ItemId");
                if (id <= 0) id = ReadIntField(e, "Id");
                var mName = id > 0 ? BagItemTracker.ResolveItemName(id) : null;
                if (string.IsNullOrEmpty(mName) && id > 0) mName = BagItemTracker.ResolveEquipName(id);
                if (string.IsNullOrEmpty(mName))
                {
                    // 诊断：元素读不出名字 → dump 元素字段（2026-08-14）
                    if (Environment.TickCount - _lastCostDiagTick > 5000)
                    {
                        _lastCostDiagTick = Environment.TickCount;
                        var sb = new System.Text.StringBuilder($"[NpcInteractAnnouncer] 材料元素字段 ({e.GetType().Name}):");
                        foreach (var f in e.GetType().GetFields(flags))
                            sb.Append(' ').Append(f.Name).Append(':').Append(f.FieldType.Name);
                        foreach (var p in e.GetType().GetProperties(flags))
                            sb.Append(" P:").Append(p.Name).Append(':').Append(p.PropertyType.Name);
                        A11yLog.Info(sb.ToString());
                    }
                    continue;
                }
                // 2026-08-14 反编译实锤：CostItemList 元素 DSCostItem 字段为
                // CostNum(需要数,私有)/OwnNum(持有数,公开)/IsEnough(是否足够,公开)，
                // ItemId 继承自 DSShowTips(公开)。旧实现猜 NeedNum/Num/ItemNum 全错。
                int need = ReadIntField(e, "CostNum");
                int own = ReadIntField(e, "OwnNum");
                bool enough = ReadBoolField(e, "IsEnough");
                var tail = enough ? "" : "，材料不足";
                if (own > 0 && need > 0) parts.Add($"需要{mName}，持有{own}，需要{need}{tail}");
                else if (need > 0) parts.Add($"需要{mName}，需要{need}{tail}");
                else parts.Add($"需要{mName}");
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NpcInteractAnnouncer] 材料数据层异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>枚举 GSUIBiList 包装（2026-08-14）。
    /// 反编译 B1UI.Script.dll 实锤：GSUIBiList`1 公开属性 ValueList:List`1，私有字段
    /// MValueList:List`1，另有 Count/索引器 Item；它**不实现 IEnumerable**，也**没有**
    /// Value/List/ItemList 属性。旧实现按 Value/List/ItemList 解包恒返回空 → 日志"列表空"
    /// 实为"解包属性名错误，列表从未被真正枚举"（材料其实一直在 CostItemList 里）。
    /// 解包顺序：ValueList 属性 → MValueList 字段 → 旧属性名兜底。</summary>
    static List<object> EnumerateList(object? v)
    {
        var result = new List<object>();
        if (v == null) return result;
        try
        {
            if (v is System.Collections.IEnumerable en && v is not string)
            {
                foreach (var e in en) { if (e != null) result.Add(e); }
                return result;
            }
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var inner = v.GetType().GetProperty("ValueList")?.GetValue(v)
                        ?? v.GetType().GetField("MValueList", flags)?.GetValue(v);
            if (inner is System.Collections.IEnumerable ien0 && inner is not string)
            {
                foreach (var e in ien0) { if (e != null) result.Add(e); }
                return result;
            }
            foreach (var pn in new[] { "Value", "List", "ItemList" })
            {
                inner = v.GetType().GetProperty(pn)?.GetValue(v);
                if (inner is System.Collections.IEnumerable ien && inner is not string)
                {
                    foreach (var e in ien) { if (e != null) result.Add(e); }
                    return result;
                }
            }
        }
        catch { }
        return result;
    }

    /// <summary>反射读 Int32 字段（含 GSUIBiProp 包装解包，2026-08-14）。</summary>
    static int ReadIntField(object? obj, string name)
    {
        if (obj == null) return 0;
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var v = obj.GetType().GetField(name, flags)?.GetValue(obj);
            if (v is int iv) return iv;
            if (v != null)
            {
                var p = v.GetType().GetProperty("Value");
                if (p?.GetValue(v) is int pv) return pv;
                var m = v.GetType().GetMethod("GetValue", Type.EmptyTypes);
                if (m?.Invoke(v, null) is int mv) return mv;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>反射读 Bool 字段（含 GSUIBiProp 包装解包，2026-08-14 材料是否足够）。</summary>
    static bool ReadBoolField(object? obj, string name)
    {
        if (obj == null) return false;
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var v = obj.GetType().GetField(name, flags)?.GetValue(obj);
            if (v is bool bv) return bv;
            if (v != null)
            {
                var p = v.GetType().GetProperty("Value");
                if (p?.GetValue(v) is bool pbv) return pbv;
            }
        }
        catch { }
        return false;
    }

    /// <summary>升阶材料文本（2026-08-14）：定位当前详情面板（葫芦页 BI_HuluDetail / 酒页
    /// BI_WineDetail，找不到回退另一个），收集面板内全部材料条目并拼接
    /// "需要三冬虫，持有2，需要5"。返回 null = 无材料条目。
    /// 2026-08-14 诊断：条目收集为 0 时 dump 材料容器子树（升级页条目类名可能异于装备页），
    /// 并记录面板定位结果——按 Y 后日志可直接定位卡点。</summary>
    static string? ReadCostTexts(UWidget root, string pageClassName)
    {
        try
        {
            // 定位面板：葫芦页优先 BI_HuluDetail，酒页优先 BI_WineDetail。
            // 2026-08-14 修复：FindChildByName 对 UserWidget 先穿透吞掉自身名字 → 恒找不到
            // 面板；改 FindChildByPrefix（先匹配自身 FName 再穿透）。
            UWidget? panel;
            if (pageClassName == "UIHuluStrength")
                panel = FindChildByPrefix(root, "BI_HuluDetail")
                        ?? FindChildByPrefix(root, "BI_WineDetail");
            else
                panel = FindChildByPrefix(root, "BI_WineDetail")
                        ?? FindChildByPrefix(root, "BI_HuluDetail");
            if (panel == null || !panel.IsValidLowLevel())
            {
                A11yLog.Info($"[NpcInteractAnnouncer] 材料读取: 详情面板未找到（{pageClassName}）");
                return null;
            }

            // 收集面板树内全部材料条目（动态条目实例名带序号，前缀匹配）
            var items = new List<UWidget>();
            FindAllByPrefix(panel, "BI_KeyCostItem", items);
            FindAllByPrefix(panel, "BI_CostItem", items);

            // 诊断：条目为 0 → dump 材料容器子树，看真实条目类名（2026-08-14 用户实测
            // "老葫芦。凡品。饮数4，升阶后5" 无材料——面板已定位但条目类名可能异于装备页）
            if (items.Count == 0 && Environment.TickCount - _lastCostDiagTick > 5000)
            {
                _lastCostDiagTick = Environment.TickCount;
                A11yLog.Info($"[NpcInteractAnnouncer] 材料读取: 面板={panel.GetFName()} 条目=0，dump 材料容器:");
                foreach (var conName in new[] { "CostItemCon", "KeyCostItemList", "CostItemList" })
                {
                    var con = WidgetTreeDumper.FindChildByName(panel, conName);
                    if (con == null || !con.IsValidLowLevel()) continue;
                    var sb = new System.Text.StringBuilder();
                    DumpTreeNames(con, 0, 4, sb);
                    A11yLog.Info($"[NpcInteractAnnouncer]   [{conName}]\n{sb}");
                }
            }

            var parts = new List<string>();
            foreach (var item in items)
            {
                if (parts.Count >= 8) break;   // 防刷屏（分页材料最多 8 页）
                // 2026-08-14 三修：材料条目运行时类型是 BUI_Button（诊断 dump 实锤 02:08:57，
                // TileView 复用按钮基类），无 TxtName 字段——数据在 CurEntryItemObj → DataStore
                // （行囊同款链路）；字段反射与树查找仅作兜底
                var mName = ReadItemFieldText(item, "TxtName") ?? ReadFieldText(item, "TxtName");
                if (string.IsNullOrEmpty(mName))
                {
                    // 2026-08-14 四修：`item is UUserWidget` 类型检查失败（BUI_Button 绑定类
                    // 未必继承标准 UUserWidget，实测无 DataStore dump 日志）——纯反射取
                    // CurEntryItemObj → DataStore，不依赖类型转换
                    var ds = TryGetEntryDataStoreAny(item);
                    var id = ds != null ? BagItemTracker.TryGetIdFromDataStore(ds) : 0;
                    if (id > 0)
                    {
                        mName = BagItemTracker.ResolveItemName(id);
                        if (string.IsNullOrEmpty(mName)) mName = BagItemTracker.ResolveEquipName(id);
                    }
                    // 诊断：每一层状态留痕（条目→条目数据→DataStore→ID），
                    // 读不出时日志直接给出断点与真实字段名（2026-08-14）
                    if (string.IsNullOrEmpty(mName) && Environment.TickCount - _lastCostDiagTick > 5000)
                    {
                        _lastCostDiagTick = Environment.TickCount;
                        try
                        {
                            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                                        | System.Reflection.BindingFlags.Instance;
                            var entry = item.GetType().GetField("CurEntryItemObj", flags)?.GetValue(item);
                            var entryType = entry?.GetType().Name ?? "null";
                            var dsType = ds?.GetType().Name ?? "null";
                            var sb = new System.Text.StringBuilder(
                                $"[NpcInteractAnnouncer] 材料链路: 条目={item.GetType().Name} entry={entryType} DataStore={dsType} id={id}");
                            if (ds != null)
                            {
                                foreach (var f in ds.GetType().GetFields(flags))
                                    sb.Append(' ').Append(f.Name);
                            }
                            else if (entry != null)
                            {
                                foreach (var f in entry.GetType().GetFields(flags))
                                    sb.Append(" E:").Append(f.Name);
                            }
                            A11yLog.Info(sb.ToString());
                        }
                        catch { }
                    }
                }
                if (string.IsNullOrEmpty(mName)) continue;
                var own = ReadItemFieldText(item, "TxtOwn") ?? ReadFieldText(item, "TxtOwn");
                var cost = ReadItemFieldText(item, "TxtCost") ?? ReadFieldText(item, "TxtCost");
                if (!string.IsNullOrEmpty(own) && !string.IsNullOrEmpty(cost))
                    parts.Add($"需要{mName}，持有{own}，需要{cost}");
                else if (!string.IsNullOrEmpty(cost))
                    parts.Add($"需要{mName}，需要{cost}");
                else
                    parts.Add($"需要{mName}");
            }
            // 诊断：条目收集到但读不出任何名字 → dump 条目类型与全部字段名（2026-08-14，
            // 字段名猜测失败时日志直接给出真实字段名）
            if (parts.Count == 0 && items.Count > 0 && Environment.TickCount - _lastCostDiagTick > 5000)
            {
                _lastCostDiagTick = Environment.TickCount;
                try
                {
                    var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                                | System.Reflection.BindingFlags.Instance;
                    var it = items[0];
                    var sb = new System.Text.StringBuilder($"[NpcInteractAnnouncer] 材料条目字段 ({it.GetType().Name}):");
                    foreach (var f in it.GetType().GetFields(flags))
                        sb.Append(' ').Append(f.Name);
                    A11yLog.Info(sb.ToString());
                }
                catch { }
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }
        catch (Exception ex)
        {
            // 2026-08-14：异常必须留痕——原静默吞异常导致"按Y无材料"无法定位
            A11yLog.Warning($"[NpcInteractAnnouncer] 材料读取异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>纯反射取条目数据对象（2026-08-14 四修）：条目控件 → CurEntryItemObj
    /// （UserObjectListEntryParams）→ DataStore。不依赖 UUserWidget 类型转换——
    /// BUI_Button 绑定类未必继承标准 UUserWidget，`item is UUserWidget` 恒 false。</summary>
    static object? TryGetEntryDataStoreAny(UWidget item)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var entry = item.GetType().GetField("CurEntryItemObj", flags)?.GetValue(item);
            if (entry == null) return null;
            return entry.GetType().GetField("DataStore", flags)?.GetValue(entry);
        }
        catch { return null; }
    }

    /// <summary>反射读取 UserWidget 条目上的绑定字段文本（2026-08-14）：
    /// 动态 TileView 条目（材料 BI_CostItem 等）控件树根不可达，但绑定类字段
    /// （UTextBlock 等）可以直接反射读。返回 null = 字段不存在/无文本。</summary>
    static string? ReadItemFieldText(UWidget item, string fieldName)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var v = item.GetType().GetField(fieldName, flags)?.GetValue(item);
            if (v is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanRichText(s!);
            }
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel())
            {
                var s = ReadWidgetTextValue(w);
                if (!string.IsNullOrEmpty(s)) return CleanRichText(s!);
            }
            if (v is UObject) return null;
            var raw = v?.ToString();
            if (!string.IsNullOrEmpty(raw) && raw != "None") return CleanRichText(raw!);
            return null;
        }
        catch { return null; }
    }

    static long _lastCostDiagTick;
    static long _lastPageFieldDiagTick;

    /// <summary>控件树递归 dump（类名[FName] 文本，2026-08-14 材料诊断用）。</summary>
    static void DumpTreeNames(UWidget? node, int depth, int maxDepth, System.Text.StringBuilder sb)
    {
        if (node == null || !node.IsValidLowLevel() || depth > maxDepth) return;
        try
        {
            var fname = node.GetFName().ToString();
            var cls = node.GetType().Name;
            var s = ReadWidgetTextValue(node);
            var text = string.IsNullOrEmpty(s) ? "" : $" \"{s}\"";
            sb.Append(' ', depth * 2).Append(cls).Append(" [").Append(fname).Append(']').AppendLine(text);
            var deref = WidgetTreeDumper.Dereference(node);
            if (deref != node) { DumpTreeNames(deref, depth + 1, maxDepth, sb); return; }
            if (node is UPanelWidget panel)
            {
                var n = panel.GetChildrenCount();
                for (int i = 0; i < n && i < 30; i++)
                    DumpTreeNames(panel.GetChildAt(i), depth + 1, maxDepth, sb);
            }
        }
        catch { }
    }

    /// <summary>收集控件树内全部名称前缀匹配的控件（2026-08-14，穿透 UserWidget 树；
    /// 2026-08-14 修复：先匹配自身 FName 再穿透——材料条目 BI_CostItem_C_2147 等
    /// UserWidget 实例名是自身名字，原实现穿透后永不被比较，材料条目收集不到）。</summary>
    static void FindAllByPrefix(UWidget? node, string prefix, List<UWidget> results)
    {
        if (node == null || !node.IsValidLowLevel()) return;
        if (node.GetFName().ToString().StartsWith(prefix, StringComparison.Ordinal))
            results.Add(node);
        var deref = WidgetTreeDumper.Dereference(node);
        if (deref != node)
        {
            FindAllByPrefix(deref, prefix, results);
            return;
        }
        if (node is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
                FindAllByPrefix(panel.GetChildAt(i), prefix, results);
        }
    }

    /// <summary>按字段名直读页面树文本（2026-08-14）：FindChildByName 深度优先取第一个命中；
    /// 富文本剥标签、占位符过滤（"名字名字"/"品质"等设计器默认值）。返回 null = 无有效文本。</summary>
    static string? ReadFieldText(UWidget root, string fieldName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, fieldName);
            if (w == null || !w.IsValidLowLevel()) return null;
            var s = ReadWidgetTextValue(w);
            if (string.IsNullOrEmpty(s)) return null;
            var c = CleanRichText(s!);
            if (string.IsNullOrEmpty(c) || c == "None" || c == "Text Block") return null;
            if (IsPlaceholderField(c)) return null;
            return c;
        }
        catch { return null; }
    }

    /// <summary>详情字段占位符（设计器默认值，探针 2026-08-13：未选中面板 TxtTier="品质"、
    /// TxtNameRuby="名字名字</>"、酒描述="此酒这般这般，甚是那般"）。</summary>
    static bool IsPlaceholderField(string c)
    {
        return c == "名字名字" || c == "品质" || c == "标题" || c.Contains("此酒这般这般");
    }

    /// <summary>
    /// 泡制页 Y 键详情（2026-08-14 子视图感知）：按 DataStore.ShowType（ESoakingShowType）
    /// 分派——WineConfig=2（更换酒类）读酒详情面板 BI_WineDetail（TxtNameRuby/TxtTier/
    /// TxtWineDesc）；MatConfig=1（更换泡制物）读 PanelDic[MatConfig] 可见面板整树文本
    /// （配置视图详情面板不在页面根树内，2026-08-14 用户实测修正）；两视图带数据兜底
    /// （酒=WineDetail.BagWine.WineId，材料=MatDetail.ItemId→物品表名+描述）。
    /// MainPage/未知：读当前仙酿描述项 BI_WineDescItem_V2，tracker 兜底。
    /// </summary>
    static string? ReadSoakingDetail(GSUIPage top)
    {
        var showType = ReadSoakingShowType(top);
        UWidget? root = null;
        try { root = top.GetRootBUIWidget() as UWidget; } catch { }

        if (showType == 2) // WineConfig 更换酒类
        {
            var parts = ReadPanelFields(root, new[] { "BI_WineDetail" },
                "TxtNameRuby", "TxtTier", "TxtWineDesc");
            if (parts.Count == 0) parts = ReadDetailWidgetTexts(top, "BIWineDetail");
            if (parts.Count == 0)
            {
                var wineId = ReadWineIdFromData(top);   // 兜底：WineDetail.BagWine
                if (wineId > 0)
                {
                    var n = BagItemTracker.ResolveItemName(wineId) ?? BagItemTracker.ResolveEquipName(wineId);
                    if (!string.IsNullOrEmpty(n)) parts.Add(n!);
                }
            }
            return parts.Count == 0 ? null : string.Join("。", parts);
        }

        if (showType == 1) // MatConfig 更换泡制物
        {
            // 2026-08-14 反编译实锤（B1UI_GSE.Script.dll）：配置视图详情面板不在页面根树内，
            // 而是页面实例字段 MatDetail（VIMatDetail 视图，非 UUserWidget），其绑定控件字段
            // TxtName/TxtTier/TxtEffectDesc 由 VIMatDetail.OnChangeItemId 直接 SetText 更新
            // （DataStore.MatDetail.ItemId 变化时，UISoakingMain.OnChangActiveItem 调用
            // MatDetail.SetItemId(选中项.Item.ItemId) 触发）。旧实现读 PanelDic[MatConfig] 整树
            // 拿到的是页面杂项文本（泡酒物/选择泡酒物/更换仙酿/放入泡酒物），树前缀又命中主页
            // 槽详情 BI_WineMatSlotDetail（只有名字、TxtTier/TxtEffectDesc 全空）——
            // → 改直接读 MatDetail 视图绑定字段；读不到再走数据层兜底（物品表名+品质+描述）。
            var parts = ReadMatDetailViewTexts(top);
            if (parts.Count == 0) parts = ReadMatDetailFromData(top);
            return parts.Count == 0 ? null : string.Join("。", parts);
        }

        // MainPage / 未知：原逻辑
        // 方案 1：仙酿描述项面板文本（与商店读 BI_ItemDetail 同思路）
        try
        {
            if (root != null)
            {
                var found = FindChildByPrefix(root, "BI_WineDescItem_V2");
                if (found != null)
                {
                    var inner = found is UUserWidget uw
                        ? WidgetTreeDumper.GetWidgetTreeRoot(uw) ?? found
                        : found;
                    var parts = new List<string>();
                    CollectTexts(inner, parts, 0);
                    if (parts.Count > 0) return string.Join("。", parts);
                }
            }
        }
        catch { }

        // 方案 2：tracker 当前泡酒物（聚焦槽位时由提取器记录）
        try
        {
            var name = BagItemTracker.ResolveCurrentName();
            if (string.IsNullOrEmpty(name)) return null;
            var desc = BagItemTracker.ResolveCurrentDescription();
            return string.IsNullOrEmpty(desc) ? name : $"{name}。{desc}";
        }
        catch { }
        return null;
    }

    /// <summary>泡制页子视图索引：DataStore.ShowType（GSUIBiProp&lt;ESoakingShowType&gt;）→ int，
    /// MainPage=0 / MatConfig=1 / WineConfig=2，读不到返回 -1。</summary>
    static int ReadSoakingShowType(GSUIPage top)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = top.GetType().GetField("DataStore", flags)?.GetValue(top);
            var st = ds?.GetType().GetField("ShowType", flags)?.GetValue(ds);
            var v = st?.GetType().GetProperty("Value")?.GetValue(st);
            return v == null ? -1 : Convert.ToInt32(v);
        }
        catch { return -1; }
    }

    /// <summary>更换泡制物视图当前材料 ID：MatDetail.ItemId（继承自 DSDetailBase，GSUIBiProp 包装）。</summary>
    static int ReadMatItemId(GSUIPage top)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = top.GetType().GetField("DataStore", flags)?.GetValue(top);
            var mat = ds?.GetType().GetField("MatDetail", flags)?.GetValue(ds);
            return ReadIntField(mat, "ItemId");
        }
        catch { return 0; }
    }

    /// <summary>
    /// 更换泡制物视图（MatConfig）材料详情 —— 直接读页面实例字段 MatDetail（VIMatDetail 视图，
    /// 非 UUserWidget）的绑定控件字段（2026-08-14 反编译 B1UI_GSE.Script.dll 实锤）：
    /// TxtName(URichTextBlock)/TxtTier(UTextBlock)/TxtEffectDesc(URichTextBlock)，由
    /// VIMatDetail.OnChangeItemId（GetItemDesc(ItemId) → SetText）实时更新，不依赖页面根树/
    /// PanelDic 面板树（两者均已被证拿不到：根树命中主页槽详情、PanelDic 树只有页面杂项文本）。
    /// 返回 [名字, 品质, 描述]。
    /// </summary>
    static List<string> ReadMatDetailViewTexts(GSUIPage top)
    {
        var result = new List<string>();
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var view = top.GetType().GetField("MatDetail", flags)?.GetValue(top);
            if (view == null)
            {
                A11yLog.Info("[NpcInteractAnnouncer] MatDetail 视图字段为 null（页面尚未构造完成？）");
                return result;
            }
            foreach (var fn in new[] { "TxtName", "TxtTier", "TxtEffectDesc" })
            {
                var s = ReadViewFieldText(view, fn);
                if (string.IsNullOrEmpty(s) || s == "None" || IsPlaceholderField(s!)
                    || result.Contains(s!, StringComparer.Ordinal)) continue;
                result.Add(s!);
            }
            if (result.Count == 0)
                A11yLog.Info($"[NpcInteractAnnouncer] MatDetail 视图字段为空（视图类型 {view.GetType().Name}）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NpcInteractAnnouncer] ReadMatDetailViewTexts 异常: {ex.GetType().Name}: {ex.Message}");
        }
        return result;
    }

    /// <summary>读视图对象（VIMatDetail 等 GSUIView）上的绑定文本控件字段
    /// （UTextBlock/URichTextBlock）文本。与 ReadItemFieldText 同逻辑，但 owner 是视图对象
    /// 而非 UWidget（VIMatDetail 是 GSUIView，不是 UUserWidget）。</summary>
    static string? ReadViewFieldText(object owner, string fieldName)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var v = owner.GetType().GetField(fieldName, flags)?.GetValue(owner);
            if (v is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanRichText(s!);
            }
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel())
            {
                var s = ReadWidgetTextValue(w);
                if (!string.IsNullOrEmpty(s)) return CleanRichText(s!);
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 更换泡制物视图材料详情数据层兜底（2026-08-14 反编译实锤）：DataStore.MatDetail
    /// （DSMatDetail，继承 DSDetailBase.ItemId: GSUIBiProp&lt;Int32&gt;）→ 物品表 GetItemDesc：
    /// Name(名) / Quality(品质，ResB1.ItemQuality 枚举) / EffectDesc(描述，ResolveItemDescription 已支持)。
    /// 完全绕开控件层。返回 [名字, 品质, 描述]。
    /// </summary>
    static List<string> ReadMatDetailFromData(GSUIPage top)
    {
        var result = new List<string>();
        var matId = ReadMatItemId(top);
        if (matId <= 0)
        {
            A11yLog.Info("[NpcInteractAnnouncer] MatDetail.ItemId 读不到（<=0），数据兜底放弃");
            return result;
        }
        var n = BagItemTracker.ResolveItemName(matId) ?? BagItemTracker.ResolveEquipName(matId);
        if (!string.IsNullOrEmpty(n)) result.Add(n!);
        var tier = ResolveItemTier(matId);
        if (!string.IsNullOrEmpty(tier)) result.Add(tier!);
        var d = BagItemTracker.ResolveItemDescription(matId);
        if (!string.IsNullOrEmpty(d) && !result.Contains(d!, StringComparer.Ordinal)) result.Add(d!);
        A11yLog.Info($"[NpcInteractAnnouncer] 数据兜底: matId={matId} parts={result.Count}");
        return result;
    }

    /// <summary>物品品质 → 中文（2026-08-14 反编译实锤：VIMatDetail.OnChangeItemId 用
    /// GSB1UIUtil.GetUIWordDescFText(505 + ItemDesc.Quality) 设置 TxtTier；ResB1.ItemQuality：
    /// Init=0 / Grey=1 凡品 / Green=2 良品 / Blue=3 上品 / Purple=4 特品 / Orange=5 仙品 / Red=6 神珍）。</summary>
    static string? ResolveItemTier(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var item = GameDBRuntime.GetItemDesc(itemId);
            if (item == null) return null;
            var q = Convert.ToInt32(item.Quality);
            return q switch
            {
                1 => "凡品",
                2 => "良品",
                3 => "上品",
                4 => "特品",
                5 => "仙品",
                6 => "神珍",
                _ => null,
            };
        }
        catch { return null; }
    }

    /// <summary>在指定前缀面板内按字段名依次直读文本（去重，任一面板命中即返回）。</summary>
    static List<string> ReadPanelFields(UWidget? root, string[] prefixes, params string[] fieldNames)
    {
        var result = new List<string>();
        if (root == null) return result;
        foreach (var prefix in prefixes)
        {
            var panel = FindChildByPrefix(root, prefix);
            if (panel == null) continue;
            foreach (var fn in fieldNames)
            {
                var s = ReadFieldText(panel, fn);
                if (!string.IsNullOrEmpty(s) && !result.Contains(s!, StringComparer.Ordinal))
                    result.Add(s!);
            }
            if (result.Count > 0) return result;
        }
        return result;
    }

    /// <summary>读页面实例的详情控件字段（BIWineDetail/BIWineMatDetail）树内全部文本
    /// （2026-08-14 泡制子视图用：静态面板字段直读，避开树前缀查找命中主页槽详情的歧义；
    /// 静态面板控件树根可达——与动态 TileView 条目不可达不同）。占位符/None/去重过滤。</summary>
    static List<string> ReadDetailWidgetTexts(GSUIPage top, string fieldName)
    {
        var result = new List<string>();
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var w = top.GetType().GetField(fieldName, flags)?.GetValue(top) as UUserWidget;
            if (w == null || !w.IsValidLowLevel()) return result;
            var root = WidgetTreeDumper.GetWidgetTreeRoot(w) ?? w;
            var raw = new List<string>();
            CollectTexts(root, raw, 0);
            foreach (var s in raw)
            {
                if (string.IsNullOrEmpty(s) || s == "None" || IsPlaceholderField(s!)
                    || result.Contains(s!, StringComparer.Ordinal)) continue;
                result.Add(s!);
            }
        }
        catch { }
        return result;
    }

    /// <summary>读页面 PanelDic[ShowType] 可见面板树内全部文本（2026-08-14 泡制更换视图：
    /// 配置视图的详情面板不在页面根树内，PanelDic 是页面权威的可见面板映射——
    /// Dictionary&lt;ESoakingShowType,UWidget&gt;，键值 0=MainPage/1=MatConfig/2=WineConfig）。
    /// 占位符/None/去重过滤。</summary>
    static List<string> ReadPanelDicTexts(GSUIPage top, int showType)
    {
        var result = new List<string>();
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var dic = top.GetType().GetField("PanelDic", flags)?.GetValue(top);
            if (dic is not System.Collections.IDictionary id) return result;
            foreach (System.Collections.DictionaryEntry e in id)
            {
                int key;
                try { key = Convert.ToInt32(e.Key); } catch { continue; }
                if (key != showType) continue;
                if (e.Value is UWidget w && w.IsValidLowLevel())
                {
                    var root = w is UUserWidget uw ? WidgetTreeDumper.GetWidgetTreeRoot(uw) ?? w : w;
                    var raw = new List<string>();
                    CollectTexts(root, raw, 0);
                    foreach (var s in raw)
                    {
                        if (string.IsNullOrEmpty(s) || s == "None" || IsPlaceholderField(s!)
                            || result.Contains(s!, StringComparer.Ordinal)) continue;
                        result.Add(s!);
                    }
                }
                break;
            }
        }
        catch { }
        return result;
    }

    /// <summary>合并去重（source 中 target 没有的项追加到尾部）。</summary>
    static void MergeUnique(List<string> target, List<string> source)
    {
        foreach (var s in source)
            if (!target.Contains(s, StringComparer.Ordinal)) target.Add(s);
    }

    /// <summary>在控件树中按名称前缀查找控件（实例名带序号时精确匹配失效，2026-08-14）。
    /// 2026-08-14 修复：先匹配自身 FName 再穿透——UserWidget 实例名（BI_HuluDetail、
    /// BI_MaterialListItem_V2_C_2147 等）是节点自身名字，原实现先 Dereference 穿透进控件树，
    /// 自身名字永远不被比较 → 找 UserWidget 类控件恒失败（升阶材料面板定位失败的根因）。</summary>
    static UWidget? FindChildByPrefix(UWidget? root, string prefix)
    {
        if (root == null || !root.IsValidLowLevel()) return null;
        if (root.GetFName().ToString().StartsWith(prefix, StringComparison.Ordinal)) return root;
        var deref = WidgetTreeDumper.Dereference(root);
        if (deref != root) return FindChildByPrefix(deref, prefix);
        if (root is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                var found = FindChildByPrefix(panel.GetChildAt(i), prefix);
                if (found != null) return found;
            }
        }
        return null;
    }

    /// <summary>反射读取文本控件内容（GetText 方法 / Text 属性 / Content 字段）。</summary>
    static string? ReadWidgetTextValue(object w)
    {
        try
        {
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = w.GetType().GetProperty("Text");
            s = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return null;
    }

    /// <summary>富文本清理：取 txt="..." 属性，剥掉 <...> 标记（同 ShopAnnouncer）。</summary>
    static string CleanRichText(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
        if (m.Success && !string.IsNullOrEmpty(m.Groups[1].Value))
            return m.Groups[1].Value;
        var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        return !string.IsNullOrEmpty(cleaned) ? cleaned : s;
    }

    /// <summary>递归收集树内全部文本（详情面板 Y 键用，深度/条数受限防刷屏）。</summary>
    static void CollectTexts(UWidget? node, List<string> parts, int depth)
    {
        if (node == null || !node.IsValidLowLevel() || depth > 8 || parts.Count >= 10) return;
        try
        {
            var s = ReadWidgetTextValue(node);
            if (!string.IsNullOrEmpty(s))
            {
                var c = CleanRichText(s!);
                if (!string.IsNullOrEmpty(c)) parts.Add(c);
            }
        }
        catch { }
        if (node is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                try { CollectTexts(panel.GetChildAt(i), parts, depth + 1); }
                catch { }
            }
        }
    }
}
