using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 兵器铸造页（UIWeaponBuild / EnPageID.WeaponBuild=46、角色兵器铸造 RoleWeaponBuild=47）朗读。
///
/// 播报约定（2026-09-11 用户要求）：打开页面不播页名——"角色兵器铸造/兵器铸造"播报已删。
/// 披挂页点进"武器切换"子页与土地庙真正的兵器铸造页是同一套页面（UIWeaponBuild），
/// 两者都不播页名；进页后由跳格子播选中武器名（页名会盖住随后的格子播报，实测吞字）。
///
/// 结构（2026-08-14 反编译实锤 + 用户 OCR 实机验证，勿猜）：
/// - 顶层页面 = UIWeaponBuild（base=UIRolePage），DataStore = DSWeaponBuild
///   - WeaponBuildPageType（EWeaponBuildPageType）：ScrollList=0 列表 / WeaponTree=1 武器树
///   - 列表模式：ItemPanel(DSItemPanel&lt;DSBagItem,DSBuildEquipItem&gt;).ActiveItem = 当前选中条目
///   - 详情/强化区：DataStore.EquipDetailCompare（DSEquipDetailCompare）
///     - CompareEquipDetail（DSEquipDetail）= 左侧「当前装备」参照件（WearEquipUid）
///     - SelectEquipDetail（DSEquipDetail）= 右侧选中件（跳格子/进入强化视图都跟着变）
///     - 2026-08-14 旧结论（"原兵器（左）将重铸为新兵器（右）"）已于 2026-09-11 用户实机证伪：
///       当时详情区左侧就是身上那件（列表只有柳木棍、身上也拿柳木棍），被误读成"重铸原料"；
///       本次身上楮白枪、选中鳞棍·亢金，左侧同样只是身上那件 → Y 键播"当前装备：X"。
/// - 详情 DSEquipDetail：GoodsId / AttrEffectId / CostItemList(GSUIBiList&lt;DSCostItem&gt;) /
///   IsUnlock / IsCurForge / IsFirstBuild / CurLevel / MaxLevel / AttrList
/// - 材料 DSCostItem（base=DSShowTips）：ItemId(基类) / CostNum / OwnNum / IsEnough
/// - 数据表 WeaponBuildDesc（ResB1）：RequireWeapon（前置武器）/ CostItem（材料 Id+Num）
///
/// <para><b>2026-10-08 六改：删掉 100ms 轮询，改挂游戏自己的回调</b>（用户要求：这一页也不许轮询）。
/// 反编译 <c>B1UI.GSUI/UIWeaponBuild.cs</c> 实锤，这一页本来就把"选中件变了"绑好了：
/// <c>OnUIPageConstructImpl</c> 里
/// <c>BindValueToCustom(…SelectEquipDetail.ItemId, OnChangeSelectDetailEquipItemId)</c>（:132，
/// 列表跳格子与武器树挪光标都走它），以及
/// <c>WeaponBuildPageType → OnChangeWeaponBuildPageType</c>（:130）＝列表↔武器树。
/// 两个回调 + 构造，取代原来的 100ms 定时器；读的还是原来那处字段
/// （<c>SelectEquipDetail</c>／<c>WeaponBuildPageType</c>），播报内容不变，只是不再有延迟、不再空转。
/// （<c>SelectEquipDetail.Uid</c> 那个回调**故意不挂**：它在同一延迟刷里先响、那一刻 ItemId 还是上一件，
/// 会在里面读出重影——理由与行号写在 <see cref="WkAccess.A11yMod.Patches.WeaponBuildPatch"/> 类注释里。）</para>
/// </summary>
public static class WeaponBuildAnnouncer
{
    /// <summary>兵器铸造播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static int _lastPageType = -1;   // 上次页面类型（-1=未初始化）
    static int _lastSelectId = -1;   // 上次选中棍子 ID（跳格子播报基线）
    static bool _baselineReady;      // 打开页基线是否已取（构造钩子写；取之前到的事件一律当基线吞掉）

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.WeaponBuild || pageId == EnPageID.RoleWeaponBuild) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听（mod 重载/卸载时调用）。六改后没有定时器可释放了。</summary>
    public static void Stop()
    {
        _active = false;
        _baselineReady = false;
    }

    static void StopListening()
    {
        _active = false;
        _baselineReady = false;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 每 2 秒兜底调用，热重载后事件通道缺失时补启动）。
    /// 六改后这里**只判断"这一页在不在台上"**（补登记/收摊），不再读字段、不再播报。</summary>
    public static void Poll()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null)
            {
                if (_active) StopListening();
                return;
            }

            bool isWeapon = topPage.GetType().Name == "UIWeaponBuild";
            if (!_active && isWeapon) TryStart();
            if (!_active) return;

            if (!isWeapon) StopListening();   // 页面已关闭：停止监听
        }
        catch { }
    }

    // ── 事件入口（A11yMod\Patches\UIWeaponBuild.cs 的三个 postfix 调用；旧 100ms 轮询体已删除）──

    /// <summary>页面构造完成：取基线（当前视图类型 + 当前选中棍），按用户要求**不播页名**。
    /// 基线取完之前到达的选中事件一律当基线吞掉——构造里的 <c>BindValueToCustom</c> 会当场回调一次。</summary>
    public static void NotifyPageBuilt(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _active = true;
            TakeBaseline(page);
            A11yLog.Info($"[WeaponBuild] 打开: 类型={_lastPageType}（事件驱动，按用户要求不播页名）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WeaponBuild] 构造钩子异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>右侧选中件变了（详情区 <c>SelectEquipDetail</c> 的 Uid / ItemId 两个回调都走这里）。
    /// 两个回调读的是同一处字段，靠 ID 去重只念一次（相邻两格同款武器＝同一个 ID，也不重念，
    /// 与旧轮询逐字同一口径）。</summary>
    public static void NotifySelectionChanged(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _active = true;
            int selectId = ReadSelectIdOf(page);
            if (!_baselineReady)   // 构造钩子没挂上/还没跑到：第一次当基线，不播（降级路径）
            {
                TakeBaseline(page);
                return;
            }
            if (selectId == _lastSelectId) return;
            _lastSelectId = selectId;
            if (selectId <= 0) return;

            // 跳格子：只播选中棍子名（详情与对比参照留到 Y 键）
            var nm = BagItemTracker.ResolveEquipName(selectId);
            if (!string.IsNullOrEmpty(nm))
            {
                A11yLog.Info($"[WeaponBuild] 格子(选中事件): {nm}");
                OnAnnounce?.Invoke(nm!);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WeaponBuild] 选中事件处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>列表↔武器树切换（<c>OnChangeWeaponBuildPageType</c> postfix）。
    /// 只认 <c>WeaponBuildPageType</c>，不看 <c>TreeId</c>——TreeId 会随选中武器跨系列变化
    /// （=选中武器的根武器），拿它当视图信号会在跳格子时反复误播"返回列表"。</summary>
    public static void NotifyPageTypeChanged(GSUIPage page)
    {
        try
        {
            if (page == null) return;
            _active = true;
            int pageType = ReadPageTypeOf(page);
            if (!_baselineReady)
            {
                TakeBaseline(page);
                return;
            }
            if (pageType == _lastPageType) return;
            _lastPageType = pageType;
            A11yLog.Info($"[WeaponBuild] 视图切换(事件): 类型={pageType}");
            OnAnnounce?.Invoke(pageType == 1 ? "锻造树" : "返回列表");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[WeaponBuild] 视图切换处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>取打开页基线：当前视图类型 + 当前选中棍（都不播）。</summary>
    static void TakeBaseline(GSUIPage page)
    {
        _lastPageType = ReadPageTypeOf(page);
        _lastSelectId = ReadSelectIdOf(page);
        _baselineReady = true;
    }

    /// <summary>读页面视图类型：0=列表 1=武器树。</summary>
    static int ReadPageTypeOf(GSUIPage page)
    {
        try
        {
            var ds = page.GetType().GetField("DataStore", _flags)?.GetValue(page);
            return ReadBiPropInt(ReadField(ds, "WeaponBuildPageType")) ?? 0;
        }
        catch { return 0; }
    }

    /// <summary>读详情区右侧选中件的武器 ID（与旧轮询同源：SelectEquipDetail.GoodsId → ItemId）。</summary>
    static int ReadSelectIdOf(GSUIPage page)
    {
        try
        {
            var ds = page.GetType().GetField("DataStore", _flags)?.GetValue(page);
            var cmp = ReadField(ds, "EquipDetailCompare");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            return ReadGoodsId(selectDetail);
        }
        catch { return 0; }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        A11yLog.Info("[WeaponBuild] 兵器铸造页监听启动（事件驱动，本页零定时器）");
    }

    /// <summary>从 DSEquipDetail 读 GoodsId（GSUIBiProp 包装）。</summary>
    static int ReadGoodsId(object? detail)
    {
        if (detail == null) return 0;
        var v = ReadBiPropInt(ReadField(detail, "GoodsId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        // 兜底：ItemId（部分详情场景）
        return ReadBiPropInt(ReadField(detail, "ItemId")) ?? 0;
    }

    /// <summary>从条目数据对象解析武器 ID（DSBuildEquipItem.EquipId，GSUIBiProp 包装）。</summary>
    static int ReadItemEquipId(object? item)
    {
        if (item == null) return 0;
        var v = ReadBiPropInt(ReadField(item, "EquipId"));
        if (v.HasValue && v.Value > 0) return v.Value;
        var raw = ReadField(item, "_EquipId");
        return ReadBiPropInt(raw) ?? 0;
    }

    /// <summary>
    /// 当前武器详情（Y 键调用）。
    /// 优先读详情区 DSEquipDetail（原/目标武器 + 实时材料拥有数，游戏 UI 同源）；
    /// 数据未就绪时回退 GameDB 数据表（属性/材料/前置武器）。
    /// 2026-09-29：补品阶（紧跟名字），与行囊/披挂页、披挂铸造页、披挂强化页口径统一
    /// ——此前这一页只有 名字/属性/状态/材料/描述，品阶念不出来（四个装备详情页里最后一个缺口）。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIWeaponBuild") return null;

            var ds = topPage.GetType().GetField("DataStore", _flags)?.GetValue(topPage);
            if (ds == null) return null;

            int pageType = ReadBiPropInt(ReadField(ds, "WeaponBuildPageType")) ?? 0;
            int treeId = ReadBiPropInt(ReadField(ds, "TreeId")) ?? 0;

            var cmp = ReadField(ds, "EquipDetailCompare");
            var compareDetail = cmp == null ? null : ReadField(cmp, "CompareEquipDetail");
            var selectDetail = cmp == null ? null : ReadField(cmp, "SelectEquipDetail");
            int compareId = ReadGoodsId(compareDetail);
            int selectId = ReadGoodsId(selectDetail);
            if (compareId <= 0 && selectId <= 0)
            {
                var ip = ReadField(ds, "ItemPanel");
                var activeProp = ip == null ? null : ReadField(ip, "ActiveItem");
                var item = activeProp?.GetType().GetProperty("Value")?.GetValue(activeProp);
                compareId = ReadItemEquipId(item);
            }

            // 详情主体：有目标武器（强化/重铸页）→ 读目标；否则读当前武器
            bool hasTarget = selectId > 0 && selectId != compareId;
            int detailId = hasTarget ? selectId : (compareId > 0 ? compareId : selectId);
            var detail = hasTarget ? selectDetail : (compareId > 0 ? compareDetail : selectDetail);
            if (detailId <= 0) return null;

            var name = BagItemTracker.ResolveEquipName(detailId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };
            // ── 对比参照件不播（2026-09-11 用户要求：切到别的武器时不必报"当前装备"）──
            // 左侧 CompareEquipDetail = 身上当前装备那把（WearEquipUid），不是重铸/锻造原料
            // （v1 误播"X将重铸为Y"已删；与 EquipBuildAnnouncer v2 同一块面板的结论一致）。
            // Y 键只描述选中那件——再报一遍身上那把属于重复信息。

            // ── 品阶（2026-09-29 补：与行囊/披挂页、披挂铸造页、披挂强化页同款链路，紧跟名字）──
            // 武器在物品表里有独立行，品阶就是那行的 Quality（2026-09-29 离线核对
            // pakdata/raw/ItemDesc.data：15xxx 兵器共 25 行，柳木棍=1 凡品 / 铜云棒=2 良品 /
            // 如意金箍棒=6 神珍；同一份底稿里 11001 头盔=5 仙品，与日志里披挂页念的"仙品"对得上）。
            // 这一页能选到的武器 = 锻造表 WeaponBuildDesc 的 24 行（_extract/WeaponBuildDesc.data 解出：
            // 15001–15022、15101、15102，全是 15xxx），逐条在 ItemDesc 里都有 Quality 且都落在
            // 1..6（离线对账，缺行 0 条、映射不出来 0 条）⇒ 这一页不会出现"念不出品阶"的空档。
            // 游戏自己判装备品阶读的也是这个字段（反编译实锤 DSEquipBuild.EquipHasBuild /
            // GetBagEquipQualityByEquipID → GameDBRuntime.GetItemDesc(id).Quality；
            // 铸造树格子底色也用 VIBuildEquipItem ← itemDesc.Quality）。
            // 所以 ResolveItemTier(武器ID) 与披挂页念的是同一套字，不新增任何自造映射。
            string? tier = null;
            try
            {
                tier = NpcInteractAnnouncer.ResolveItemTier(detailId);
                if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);
            }
            catch { }

            // ── 属性（装备表 AttrEffectId，与披挂铸造同款链路）──
            var attrText = BagItemTracker.ResolveEquipAttributeText(detailId);
            if (!string.IsNullOrEmpty(attrText)) parts.Add(attrText!);

            // ── 详情数据状态（IsFirstBuild/IsCurForge/IsUnlock）──
            if (detail != null)
            {
                if (ReadFieldBool(detail, "IsFirstBuild")) parts.Add("首次锻造");
                if (!ReadFieldBool(detail, "IsUnlock")) parts.Add("未解锁，不可锻造");
            }

            // ── 材料（优先详情区 CostItemList 实时数据，兜底数据表）──
            var costText = detail != null ? BagItemTracker.BuildEquipCostTextFromDetail(detail) : null;
            if (string.IsNullOrEmpty(costText)) costText = BuildCostTextFromTable(detailId);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);

            // ── 关键道具（解锁该武器所需的特殊材料，CostItemList 不含；漏报会误以为材料齐了）──
            var keyText = detail != null ? BagItemTracker.BuildKeyCostTextFromDetail(detail) : null;
            if (string.IsNullOrEmpty(keyText)) keyText = BuildKeyCostTextFromTable(detailId);
            if (!string.IsNullOrEmpty(keyText)) parts.Add(keyText!);

            // ── 前置武器（未解锁时）──
            if (!hasTarget)
            {
                var require = ReadRequireWeaponName(detailId);
                if (!string.IsNullOrEmpty(require)) parts.Add($"需要先拥有{require}");
            }

            // ── 文字描述 ──
            var desc = B1WidgetResolvers.CleanEquipName(
                GameDBRuntime.GetEquipDesc(detailId)?.EquipEffectDesc);
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            var text = parts.Count > 0 ? string.Join("。", parts) : null;
            // 留痕（2026-09-29：与行囊/披挂页、披挂铸造页、披挂强化页同款，一次按键一行。
            // 这一页此前没有按键日志，"品阶到底接上没"只能靠耳朵）。
            A11yLog.Info($"[WeaponBuild] 兵器Y键: equipId={detailId} 品阶={tier ?? "无"} 完整={text}");
            return text;
        }
        catch { return null; }
    }

    /// <summary>锻造材料文本（数据表兜底）：WeaponBuildDesc.CostItem（ResB1.ItemOne：Id+Num）。</summary>
    static string? BuildCostTextFromTable(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            var cost = ReadField(desc, "costItem_") as System.Collections.IList;
            if (cost == null || cost.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in cost)
            {
                if (c == null) continue;
                int id = ReadFieldInt(c, "id_");
                int num = ReadFieldInt(c, "num_");
                if (id <= 0 || num <= 0) continue;
                var matName = id == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(id);
                if (string.IsNullOrEmpty(matName)) continue;
                parts.Add($"{matName}{num}个");
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>关键道具文本（数据表兜底）：WeaponBuildDesc.KeyItemList（ResB1.ItemOne：Id+Num）。</summary>
    static string? BuildKeyCostTextFromTable(int equipId)
    {
        try
        {
            if (equipId <= 0) return null;
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            var keys = ReadField(desc, "keyItemList_") as System.Collections.IList;
            if (keys == null || keys.Count == 0) return null;

            var parts = new List<string>();
            foreach (var k in keys)
            {
                if (k == null) continue;
                int id = ReadFieldInt(k, "id_");
                int num = ReadFieldInt(k, "num_");
                if (id <= 0 || num <= 0) continue;
                var name = id == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(id);
                if (string.IsNullOrEmpty(name)) continue;
                parts.Add($"{name}{num}个");
            }
            return parts.Count > 0 ? "关键道具：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>前置武器名（WeaponBuildDesc.RequireWeapon → EquipDesc.EquipName）。</summary>
    static string? ReadRequireWeaponName(int equipId)
    {
        try
        {
            var desc = GameDBRuntime.GetWeaponBuildDesc(equipId);
            if (desc == null) return null;
            int require = ReadFieldInt(desc, "requireWeapon_");
            if (require <= 0) return null;
            return BagItemTracker.ResolveEquipName(require);
        }
        catch { return null; }
    }

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
    {
        try
        {
            return obj?.GetType().GetField(name, _flags)?.GetValue(obj);
        }
        catch { return null; }
    }

    static int ReadFieldInt(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            return v is int i ? i : 0;
        }
        catch { return 0; }
    }

    static bool ReadFieldBool(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            if (v is bool b) return b;
            return ReadBiPropInt(v) == 1;
        }
        catch { return false; }
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段；bool/int 通用）。</summary>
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
            if (v is bool b) return b ? 1 : 0;
            return null;
        }
        catch { return null; }
    }
}
