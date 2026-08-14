using CommB1;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 修行页=法术整备（UITalentMain / EnPageID.TalentMain=29）法术朗读（2026-08-15 适配）。
///
/// 结构（2026-08-15 探针实锤，勿猜）：
/// - 顶层页面 = UITalentMain，DataStore = DSLearnTalent
///   - SpellTypes（List&lt;BtlB1.SpellType&gt;）= 法术类型顺序 [奇术,身法,毫毛,变身]
///   - 顶部法术槽位图标（BI_SkillIcon_GP_*，纯图无文本）：父链 SkillIconCon{N}_GP，
///     N 对应 SpellTypes[N-1]（Con1=奇术 Con4=变身，探针实锤）
///   - 法术子条目（BI_SkillChildNew_C，纯图无文本）：聚焦时 CurSelectedSpellId 实时更新
///   - WorkingSpellTab = 当前类型标签（1 基索引，同 SpellTypes）
/// - 穿戴法术：GSG.GamePlayer.Actor.Wear.SpellList（CommB1.DSSpellItem：Type+SpellId）
/// - 法术名/描述：GameDBRuntime.GetSpellDesc(id) → Name/InputDesc 是本地化 key
///   （如 "SpellDesc.5930.Name"）→ B1WidgetResolvers.ResolveFText 解析中文
/// - Y 键详情：页面树详情控件 TxtName(UGSScaleText)/TxtSpellType/TxtCd/TxtCost/TxtEnergy
///   （游戏实时算好，探针实锤：定身法/主动/50秒/50点/150点）
/// </summary>
public static class SpellBuildAnnouncer
{
    /// <summary>播报触发（A11yMod 层订阅朗读，当前 extractor 直接返回文本不订阅）。</summary>
    public static event Action<string>? OnAnnounce;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    // ── 法术类型中文名（BtlB1.SpellType 枚举：1身法 2毫毛 3奇术 4变身 5体术 6-8棍 9坐骑 10根基 11棍法）──
    static readonly Dictionary<string, string> _typeNames = new()
    {
        ["ShenFa"] = "身法",
        ["HaoMao"] = "毫毛",
        ["QiShu"] = "奇术",
        ["BianShen"] = "变身",
        ["TiShu"] = "体术",
        ["QingGun"] = "轻棍",
        ["ZhongGun"] = "重棍",
        ["YuGun"] = "棍法",
        ["Ride"] = "坐骑",
        ["Base"] = "根基",
        ["Advanced"] = "棍法",
    };

    /// <summary>顶层页面是否修行页（法术整备）。</summary>
    static GSUIPage? GetTopPage()
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UITalentMain") return top;
        }
        catch { }
        return null;
    }

    static object? GetDataStore(GSUIPage page) => ReadField(page, "DataStore");

    /// <summary>
    /// 当前是否"法术整备"(SpellConfig)视图。
    /// DSLearnTalent.ShowType：LearnTalent=1（根基/棍法天赋树）ResetTalent=2 SpellConfig=3（奇术/身法/毫毛/变身）。
    /// Y 键据此分流：SpellConfig → 法术详情；否则 → 天赋详情。
    /// </summary>
    public static bool IsSpellConfigView()
    {
        try
        {
            var page = GetTopPage();
            if (page == null) return false;
            var ds = GetDataStore(page);
            var showType = ReadField(ds, "ShowType");
            return showType != null && showType.ToString() == "SpellConfig";
        }
        catch { return false; }
    }

    /// <summary>法术类型顺序（SpellTypes 反射读取，空则默认四法术类型）。</summary>
    static List<string> GetSpellTypes(object? ds)
    {
        var list = new List<string>();
        try
        {
            var st = ReadField(ds, "SpellTypes") as System.Collections.IEnumerable;
            if (st != null)
                foreach (var t in st)
                    if (t != null) list.Add(t.ToString()!);
        }
        catch { }
        if (list.Count == 0) list.AddRange(new[] { "QiShu", "ShenFa", "HaoMao", "BianShen" });
        return list;
    }

    /// <summary>
    /// 当前选中法术 ID。
    /// 可靠源 = DSSpellDetail.CurSelectedSpell（驱动详情面板 TxtName 同帧更新的那个，
    /// 反编译 IL 实锤 VISpellDetail.OnChangeCurSelectSpell 吃的是它）。
    /// DSLearnTalent.CurSelectedSpellId 聚焦不同步（探针实锤两次聚焦同值），只作兜底。
    /// </summary>
    public static int GetCurSelectedSpellId()
    {
        try
        {
            var store = ShareDStoreRef<DSSpellDetail>.GetRefInstance().GetInstance();
            if (store != null && store.CurSelectedSpell != null)
            {
                var dsspell = store.CurSelectedSpell.Value;
                if (dsspell != null && dsspell.SpellId != null)
                {
                    int id = dsspell.SpellId.Value;
                    if (id > 0) return id;
                }
            }
        }
        catch { }

        // 兜底：旧字段（可能不同步，仅当 DSSpellDetail 单例取不到时用）
        try
        {
            var page = GetTopPage();
            if (page != null)
            {
                var ds = GetDataStore(page);
                return ReadBiPropInt(ReadField(ds, "CurSelectedSpellId")) ?? 0;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// 当前选中天赋 ID。
    /// 可靠源 = DSSpellDetail.CurSelectedTalent（反编译实锤 VISpellTypePanel.OnFocusItem
    /// 聚焦时 GenASpellDetail.SetCurSelectedTalent 写入，且 mod 的聚焦 Postfix 在其后执行，
    /// 故读取时已是最新）。变身/rank 天赋条目容器名是 "Con_{idx}"（不含 id），必须走这里。
    /// </summary>
    public static int GetCurSelectedTalentId()
    {
        try
        {
            var store = ShareDStoreRef<DSSpellDetail>.GetRefInstance().GetInstance();
            if (store != null && store.CurSelectedTalent != null)
            {
                var talent = store.CurSelectedTalent.Value;
                if (talent != null)
                {
                    int id = talent.TalentId;
                    if (id > 0) return id;
                }
            }
        }
        catch { }
        return 0;
    }

    /// <summary>当前类型标签（1 基索引 → SpellTypes 下标 N-1，探针实锤 WorkingSpellTab=4=变身）。</summary>
    static int GetWorkingSpellTab(object? ds)
        => ReadBiPropInt(ReadField(ds, "WorkingSpellTab")) ?? 0;

    /// <summary>按类型查当前穿戴法术 ID（Wear.SpellList：Type+SpellId，0=未装备）。</summary>
    static int GetWearSpellId(string typeName)
    {
        try
        {
            if (GSG.GamePlayer?.Actor?.Wear == null) return 0;
            var spellList = GSG.GamePlayer.Actor.Wear.SpellList;
            if (spellList == null) return 0;
            foreach (var s in spellList.ValueList)
            {
                if (s == null) continue;
                object? type = null, id = null;
                try { type = s.GetType().GetProperty("Type")?.GetValue(s); } catch { }
                try { id = s.GetType().GetProperty("SpellId")?.GetValue(s); } catch { }
                if (type != null && type.ToString() == typeName)
                    return id is int iv && iv > 0 ? iv : 0;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>类型中文名（枚举值/名称均可）。</summary>
    public static string ResolveSpellTypeName(string? typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return "法术";
        return _typeNames.TryGetValue(typeName, out var cn) ? cn : typeName;
    }

    /// <summary>法术名：优先详情面板 TxtName（游戏实时填充，聚焦同帧同步，探针实锤）；
    /// 兜底 GetItemDesc 物品表（游戏 TxtName 填充链路：ItemDesc.Name → ToFTextRemoveRich，IL 实锤）。
    /// 注意：SpellDesc.Name 的 key（如 "SpellDesc.5930.Name"）不在本地化表，ToFText 解析为空（探针实锤）。</summary>
    public static string? ResolveSpellName(int spellId)
    {
        try
        {
            // 兜底：物品表（游戏 TxtName 同源）
            if (spellId > 0)
            {
                var item = GameDBRuntime.GetItemDesc(spellId);
                if (item != null)
                {
                    var name = B1WidgetResolvers.CleanEquipName(item.Name);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
                var spell = GameDBRuntime.GetSpellDesc(spellId);
                if (spell != null)
                {
                    var name2 = B1WidgetResolvers.CleanEquipName(spell.Name);
                    if (!string.IsNullOrEmpty(name2)) return name2;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// 法术描述：物品表 ItemDesc.Desc + BriefDesc（游戏 TxtSpellDesc 同源）。
    /// IL 实锤（VISpellDetail.OnChangeCurSelectSpell 2026-08-15）：
    ///   TxtSpellDesc       = GSLocalization.ToFText(ItemDesc.Desc)
    ///   TxtTransSpellBrief = ToFTextFillPre(ItemDesc.BriefDesc, "SpellDetail_Desc")
    ///   TxtTransSpellDesc  = ToFTextFillPre(ItemDesc.Desc, "SpellTrans_Desc")
    /// 旧实现读 SpellDesc.InputDesc 是错的——那只是输入提示（TxtInputTipsSpell/Trans 用），
    /// 且 key "SpellDesc.xxx.InputDesc" 不在本地化表（探针实锤解析为空），主描述在物品表。
    /// </summary>
    static string? ResolveSpellDescription(int spellId)
    {
        try
        {
            if (spellId <= 0) return null;
            var item = GameDBRuntime.GetItemDesc(spellId);
            if (item == null) return null;
            var parts = new List<string>();
            // Desc = 主描述（普通/变身都填）；BriefDesc = 变身简介。顺序 Desc 优先。
            foreach (var raw in new[] { item.Desc, item.BriefDesc })
            {
                var text = CleanDesc(raw);
                if (!string.IsNullOrEmpty(text) && !parts.Contains(text, StringComparer.Ordinal))
                    parts.Add(text!);
            }
            return parts.Count > 0 ? string.Join("。", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>清理描述文本：本地化解析（ToFText）+ 剥富文本标记 + 剥 {} 占位/输入动作 token
    /// （变身描述模板用 ToFTextFillPre 填富文本前缀，TTS 无需占位符）。</summary>
    static string? CleanDesc(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            var text = B1WidgetResolvers.CleanEquipName(raw);
            if (string.IsNullOrEmpty(text)) return null;
            return B1WidgetResolvers.CleanRichText(text);
        }
        catch { return null; }
    }

    /// <summary>整数原样、小数保留一位。</summary>
    static string FormatNum(float v)
        => v == (float)Math.Floor(v) ? ((int)v).ToString() : v.ToString("0.#");

    /// <summary>安全调用数据库查询（异常/未命中返回 null），避免单次 DB 异常击穿整个播报。</summary>
    static T? Db<T>(Func<T> f) where T : class
    {
        try { return f(); }
        catch { return null; }
    }

    /// <summary>
    /// 槽位图标聚焦文本（BI_SkillIcon_GP_*，父链 SkillIconCon{N}_GP）。
    /// 输出："奇术，已装备定身法" / "身法，未装备"。
    /// </summary>
    public static string? GetSlotText(int slotIndex)
    {
        try
        {
            var page = GetTopPage();
            if (page == null) return null;
            var ds = GetDataStore(page);
            var types = GetSpellTypes(ds);
            if (slotIndex < 1 || slotIndex > types.Count) return null;
            var typeName = types[slotIndex - 1];
            var cn = ResolveSpellTypeName(typeName);
            var wearId = GetWearSpellId(typeName);
            if (wearId > 0)
            {
                var spellName = ResolveSpellName(wearId);
                if (!string.IsNullOrEmpty(spellName)) return $"{cn}，已装备{spellName}";
                return $"{cn}，已装备";
            }
            return $"{cn}，未装备";
        }
        catch { return null; }
    }

    /// <summary>
    /// 法术子条目聚焦文本（BI_SkillChildNew_C）。
    /// 输出："定身法，奇术，已装备"（法术名 + 类型 + 法术级穿戴状态）。
    /// 2026-08-15 修复：类型/穿戴状态不再依赖 WorkingSpellTab（聚焦不同步，探针实锤
    /// 聚焦定身法仍读到"变身"），改为用可靠 spellId → SpellDesc.Type 推导类型。
    /// </summary>
    public static string? GetChildText()
    {
        try
        {
            var page = GetTopPage();
            if (page == null) return null;
            var root = page.GetRootBUIWidget();
            bool rootValid = root != null && root.IsValidLowLevel();

            int spellId = GetCurSelectedSpellId();   // 可靠源 DSSpellDetail

            // 名字：详情面板 TxtName 优先（同帧同步），数据表兜底
            string? name = rootValid ? ReadChildText(root!, "TxtName") : null;
            if (string.IsNullOrEmpty(name))
                name = ResolveSpellName(spellId);
            if (string.IsNullOrEmpty(name)) return null;

            // 类型：SpellDesc.Type 推导（WorkingSpellTab 聚焦不同步，不可靠）
            var spell = spellId > 0 ? Db(() => GameDBRuntime.GetSpellDesc(spellId)) : null;
            string typeName = spell != null ? spell.Type.ToString() : "";
            var cn = ResolveSpellTypeName(typeName);

            var parts = new List<string> { name! };
            if (!string.IsNullOrEmpty(cn) && cn != name) parts.Add(cn);

            // 穿戴状态：法术级（可靠 spellId 对比该类型已装备法术，不再比名字）
            if (!string.IsNullOrEmpty(typeName) && spellId > 0)
                parts.Add(GetWearSpellId(typeName) == spellId ? "已装备" : "未装备");

            return string.Join("，", parts);
        }
        catch { return null; }
    }

    /// <summary>
    /// Y 键详情（修行页法术整备）：
    /// 名字。类型。[冷却X。消耗X。| 神力消耗X。]描述。
    /// 2026-08-15 修复（IL 实锤 VISpellDetail.OnChangeCurSelectSpell）：
    /// - 描述改用物品表 ItemDesc.Desc/BriefDesc（旧读 SpellDesc.InputDesc 是输入提示且 key 不解析）。
    /// - 变身（SpellDesc.Type=4 BianShen）：游戏里 TxtCd/TxtCost 填 "--"/0（无意义），
    ///   只播"神力消耗"（SpellDesc.FloatParam[0]）；普通法术才读 TxtCd/TxtCost 控件。
    /// - 类型用 SpellDesc.IsPassive（主动/被动），控件 TxtSpellType 兜底。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var page = GetTopPage();
            if (page == null) return null;
            var root = page.GetRootBUIWidget();
            bool rootValid = root != null && root.IsValidLowLevel();

            int spellId = GetCurSelectedSpellId();
            var spell = spellId > 0 ? Db(() => GameDBRuntime.GetSpellDesc(spellId)) : null;
            var item = spellId > 0 ? Db(() => GameDBRuntime.GetItemDesc(spellId)) : null;

            // 名字：详情面板 TxtName 优先（游戏实时填充，聚焦同帧同步）；数据表兜底
            string? name = rootValid ? ReadChildText(root!, "TxtName") : null;
            if (string.IsNullOrEmpty(name))
                name = item != null ? B1WidgetResolvers.CleanEquipName(item.Name) : null;
            if (string.IsNullOrEmpty(name))
                name = ResolveSpellName(spellId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };

            // 类型：主动/被动（SpellDesc.IsPassive）；控件兜底
            string? type = spell != null ? ((int)spell.IsPassive == 1 ? "被动" : "主动") : null;
            if (string.IsNullOrEmpty(type) && rootValid)
                type = ReadChildText(root!, "TxtSpellType");
            if (!string.IsNullOrEmpty(type)) parts.Add(type!);

            bool isTransform = spell != null && (int)spell.Type == 4;   // BtlB1.SpellType.BianShen = 4 变身

            if (isTransform)
            {
                // 变身：只播神力消耗（FloatParam[0]），冷却/消耗是 "--"/0 无意义不播
                if (spell!.FloatParam != null && spell.FloatParam.Count > 0)
                    parts.Add($"神力消耗{FormatNum(spell.FloatParam[0])}");
            }
            else if (rootValid)
            {
                // 普通法术：读控件（游戏实时算好，探针实锤）；不读 TxtEnergy（非变身恒为陈旧值）
                var cd = ReadChildText(root!, "TxtCd");
                if (!string.IsNullOrEmpty(cd)) parts.Add($"冷却{cd}");
                var cost = ReadChildText(root!, "TxtCost");
                if (!string.IsNullOrEmpty(cost))
                    parts.Add(cost!.StartsWith("神力", StringComparison.Ordinal) ? cost! : $"消耗{cost}");
            }

            // 描述：物品表 Desc/BriefDesc（游戏 TxtSpellDesc 同源，IL 实锤）。
            // 变身 = 简介(BriefDesc,如"赤浪三分，灼灼逼人") + 详情(Desc,如"轻击偃月...")；
            // 普通法术只用 Desc。控件/输入提示兜底。
            string? desc;
            if (isTransform)
            {
                var brief = CleanDesc(item?.BriefDesc);
                var full = CleanDesc(item?.Desc);
                var dp = new List<string>();
                if (!string.IsNullOrEmpty(brief)) dp.Add(brief!);
                if (!string.IsNullOrEmpty(full)) dp.Add(full!);
                desc = dp.Count > 0 ? string.Join("。", dp) : null;
            }
            else
            {
                desc = CleanDesc(item?.Desc) ?? CleanDesc(item?.BriefDesc);
            }
            if (string.IsNullOrEmpty(desc) && rootValid)
                desc = ReadChildText(root!, "TxtSpellDesc");
            if (string.IsNullOrEmpty(desc) && spell != null)
                desc = CleanDesc(spell.InputDesc);   // 输入提示（最后兜底，非常规描述）
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            return string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>按名称读页面树子文本（UTextBlock/UGSScaleText 等 GetText/Text/Content 链路）。</summary>
    static string? ReadChildText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            if (w is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "Text Block") return s;
            }
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var t = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            var p = w.GetType().GetProperty("Text");
            t = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，内容在 Content 字段
            var f = w.GetType().GetField("Content", _flags);
            var cv = f?.GetValue(w);
            t = cv?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "None") return t;
        }
        catch { }
        return null;
    }

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try { return obj?.GetType().GetField(name, _flags)?.GetValue(obj); }
        catch { return null; }
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段）。</summary>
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
}
