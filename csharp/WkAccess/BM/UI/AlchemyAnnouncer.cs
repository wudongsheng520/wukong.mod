using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 炼丹页朗读（2026-08-18 反编译 B1UI_GSE.Script.dll 实锤）：
/// - EnPageID.MedicineRecipe=43 → UIMedicineRecipe（药方格子页 / 从土地庙进入炼丹）
/// - EnPageID.Alchemy=44 → UIAlchemy（炼丹主页 / 药方页点格子后进入，含确认子页）
///
/// 结构：
/// - 两个页面 DataStore 不同（DSMedicineRecipe / DSAlchemy），但共用同型字段：
///   - RecipeDetail（DSRecipeDetail）：RecipeId（= 当前选中药方 ID，选中格子即设置）/
///     MaterialList（GSUIBiList&lt;DSCostItem&gt;：材料，含 ItemId/CostNum/OwnNum/IsEnough）/
///     MoneyCostItem（DSCostItem：灵蕴，含 OwnNum/IsEnough）——文档记载的权威"灰显"判定源
///   - TargetRecipeItem（DSMedicineSecConfirm 继承 DSSecConfirm）：确认子页
///     - ItemId（当前选中）/ QuantitySelector（DSQuanController：Num 数量/MaxNum 上限）/
///       MoneyCostItem（灵蕴 RealCostNum=总费用）/ CostItems（材料清单）
///     - 子页显示信号：CanSetNum=true → QuantitySelector.SetVisable（OnChangeCanSetNum 实锤）
/// - 药方数据表 ItemRecipeDesc（ResB1，GetItemRecipeDesc 查）：TargetItem（成品药 Id+Num）/
///   MaterialList（材料 Id+Num）/ CostMoney（灵蕴）/ SuccessRate（成功率）/ KeyItemId
/// - 格子播报：聚焦事件驱动（NotifyCellFocus，2026-08-30 改——原 200ms 轮询有延迟不跟手，
///   轮询列表态格子段当时已删，只剩确认子页那一段；确认子页那一段 2026-10-10 §四.8 也改订 prop 了）；
///   另负责：打开报"炼丹"、Y 键详情（成品名+品质+描述+材料+灵蕴）、确认子页播报。
/// </summary>
public static class AlchemyAnnouncer
{
    /// <summary>炼丹播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static string? _lastAlchemyAttrText;   // 炼丹属性提升展示防重（"生命上限+30点"）
    static long _lastAttrAnnounceTick;     // 上次属性提升播报时间（Environment.TickCount）
    static bool _firstFocusPending;   // 打开后首个格子聚焦待吞（防打断页面名"炼丹"）
    static int _lastRecipeId = -1;    // 当前药方 ID（-1=未初始化）
    static int _lastConfirmItemId;    // 确认子页当前物品 ID（0=子页未开）
    static int _lastConfirmNum;       // 确认子页当前数量（0=未就绪）
    static bool _readyWaitedOnce;     // 子页刚打开时"等数量就绪"的一次性延时是否已挂过（每次打开只等一次）
    static System.Threading.Timer? _readyTimer;   // 一次性：子页数量未就绪时 600ms 后按当时的值念
    // 2026-08-27 性能优化（老师方案）：原 50ms 是全代码库最快的轮询 → 降到 200ms。
    // 2026-10-10 性能改造（§四.8）：那支 200ms 读值表整支删除，改订 prop + 钩 UpdateContent。
    const int ConfirmReadyWaitMs = 600;   // 子页刚打开时等"数量"就绪的上限（原 3×200ms）

    // ── prop 订阅句柄（2026-10-10：替掉 200ms 读值表）──
    // 2026-10-11 清理：这里原来还存了一份 DataStore 句柄（_ds），只写不读——订阅与退订只用下面那三个
    // prop 句柄 + _confirm，DataStore 由活着的页面自己持有，那份副本已删。
    static object? _confirm;                     // DataStore.TargetRecipeItem（DSMedicineSecConfirm）
    static GSUIBiProp<bool>? _canInputProp;      // TargetRecipeItem.CanInput（子页开/关信号）
    static GSUIBiProp<int>? _itemIdProp;         // TargetRecipeItem.ItemId（药方更换）
    static GSUIBiProp<int>? _confirmNumProp;     // TargetRecipeItem.QuantitySelector.Num（数量）
    static GSUIBiProp<bool>.ValueChangedHandler? _hCanInput;
    static GSUIBiProp<int>.ValueChangedHandler? _hItemId;
    static GSUIBiProp<int>.ValueChangedHandler? _hConfirmNum;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.MedicineRecipe || pageId == EnPageID.Alchemy) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>页面关闭通知（SceneMonitor.OnEvtUIActived 的 active=false 分支调用）：
    /// 2026-10-10 起 200ms 表已删，退订与停表必须靠这个事件。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        if (pageId == EnPageID.MedicineRecipe || pageId == EnPageID.Alchemy) StopListening();
    }

    /// <summary>停止监听、退订并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _readyTimer?.Dispose(); } catch { }
        _readyTimer = null;
        UnsubscribeProps();
    }

    static void StopListening()
    {
        _active = false;
        try { _readyTimer?.Dispose(); } catch { }
        _readyTimer = null;
        UnsubscribeProps();
    }

    // ─────────────── 游戏通知订阅（2026-10-10 性能改造：替掉 200ms 读值表） ───────────────
    // 游戏自己把这四条全订了（_decomp-b1ui\B1UI.GSUI\DSSecConfirm.cs:52-57，UIMedicineRecipe.cs:44-48）。
    // 一律 prop.OnValueChanged += handler：BindValueToCustom 是 protected，Mod 从外部调不到。

    /// <summary>订这一页自己的 prop（页面激活时调一次；DS 随页面销毁，关页即退订）。</summary>
    static void SubscribeProps(GSUIPage topPage)
    {
        try
        {
            var ds = ReflectCache.FieldValue(topPage, "DataStore");
            if (ds == null) { A11yLog.Warning("[Alchemy] 订 prop 失败: 拿不到 DataStore"); return; }
            UnsubscribeProps();
            _confirm = ReflectCache.FieldValue(ds, "TargetRecipeItem");

            _canInputProp = ReadField(_confirm, "CanInput") as GSUIBiProp<bool>;
            if (_canInputProp != null)
            {
                _hCanInput ??= OnConfirmCanInputChanged;
                _canInputProp.OnValueChanged += _hCanInput;
            }
            _itemIdProp = ReadField(_confirm, "ItemId") as GSUIBiProp<int>;
            if (_itemIdProp != null)
            {
                _hItemId ??= OnConfirmItemIdChanged;
                _itemIdProp.OnValueChanged += _hItemId;
            }
            var qs = ReadField(_confirm, "QuantitySelector");
            _confirmNumProp = ReadField(qs, "Num") as GSUIBiProp<int>;
            if (_confirmNumProp != null)
            {
                _hConfirmNum ??= OnConfirmNumChanged;
                _confirmNumProp.OnValueChanged += _hConfirmNum;
            }

            // 订阅时按当前值对账一次（值相等不发，不对账会漏掉"热重载时子页已开着"）
            _lastConfirmItemId = 0;
            _lastConfirmNum = 0;
            _readyWaitedOnce = false;
            A11yLog.Info($"[Alchemy] 已订 prop: CanInput={_canInputProp != null} " +
                $"ItemId={_itemIdProp != null} 数量={_confirmNumProp != null}");
            if (ReadBoolProp(ReadField(_confirm, "CanInput"))) AnnounceConfirm();
        }
        catch (Exception ex) { A11yLog.Warning($"[Alchemy] 订 prop 异常: {ex.GetType().Name}: {ex.Message}"); }
    }

    static void UnsubscribeProps()
    {
        try { if (_canInputProp != null && _hCanInput != null) _canInputProp.OnValueChanged -= _hCanInput; } catch { }
        try { if (_itemIdProp != null && _hItemId != null) _itemIdProp.OnValueChanged -= _hItemId; } catch { }
        try { if (_confirmNumProp != null && _hConfirmNum != null) _confirmNumProp.OnValueChanged -= _hConfirmNum; } catch { }
        _canInputProp = null;
        _itemIdProp = null;
        _confirmNumProp = null;
        _confirm = null;
    }

    /// <summary>子页开（CanInput=true）→ 念一次；关（false）→ 复位确认页账。</summary>
    static void OnConfirmCanInputChanged(ChangeReason reason, bool oldValue, bool newValue)
    {
        try
        {
            if (!_active) return;
            _readyWaitedOnce = false;
            if (!newValue)
            {
                _lastConfirmItemId = 0;
                _lastConfirmNum = 0;
                return;
            }
            AnnounceConfirm();
        }
        catch { }
    }

    /// <summary>药方更换（ItemId）→ 子页开着就重念一次。</summary>
    static void OnConfirmItemIdChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_active) return;
            _readyWaitedOnce = false;
            if (ReadBoolProp(ReadField(_confirm, "CanInput"))) AnnounceConfirm();
        }
        catch { }
    }

    /// <summary>数量变化（QuantitySelector.Num）→ 子页开着就重念一次。</summary>
    static void OnConfirmNumChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_active) return;
            if (ReadBoolProp(ReadField(_confirm, "CanInput"))) AnnounceConfirm();
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _firstFocusPending = true;
        _lastRecipeId = -1;
        _lastConfirmItemId = 0;
        _lastConfirmNum = 0;
        _readyWaitedOnce = false;
        A11yLog.Info("[Alchemy] 炼丹页监听启动");
        // 属性提升刚播过（3 秒内），跳过"炼丹"——防止掉落展示短暂顶掉炼丹页后，
        // 重激活时的"炼丹"（interrupt:true）打断正在念的属性提升文本（2026-09-04）。
        if (Environment.TickCount - _lastAttrAnnounceTick >= 3000)
            OnAnnounce?.Invoke("炼丹");

        // 2026-10-10 性能改造（§四.8）：这里原来是 200ms 周期表（2026-08-18 为"调数量后播报
        // 延迟 2 秒"而建）——现在改订 TargetRecipeItem 的 prop，数量变化当拍播报，表已删。
        var topPage = GSG.UIMgr?.GetStackTopUIPage();
        if (topPage == null)
        {
            A11yLog.Warning("[Alchemy] 启动时拿不到炼丹页实例，本次订不上 prop");
            return;
        }
        SubscribeProps(topPage);
    }

    /// <summary>打开后首个格子聚焦是否吞掉（true=吞）：页面名"炼丹"播报期间，
    /// 首个格子的聚焦朗读（interrupt:true）会打断页面名，故吞掉首个、仅后续导航播格子名。
    /// BagTabAnnouncer 在炼丹页守卫里调用（2026-08-18）。</summary>
    public static bool EatFirstFocus()
    {
        if (!_firstFocusPending) return false;
        _firstFocusPending = false;
        return true;
    }

    /// <remarks>原 200ms 轮询体（2026-10-10 删除）里的两条历史结论仍然成立，子页判据沿用：
    /// ① 子页打开信号 = <c>TargetRecipeItem.CanInput == true</c>（DSSecConfirm.CanInput；
    /// 反编译实锤：UIMedicineRecipe.OnChangeIsPrescriptionPage 切到制作形态时调 SetCanInput，
    /// 列表态 false）；
    /// ② 2026-08-18 误判修复：不能用 BIMedicineSecConfirm 控件可见性——该面板列表态也渲染
    /// （常驻，仅动画切换形态），会把跳格子误播成"炼制X.数量1…"完整详情、Y 键全被吞进子页分支。
    /// ItemId 选中即设（DoASetTargetRecipe → SetItemId），仅作内容标识。</remarks>

    /// <summary>炼丹格子聚焦入口（2026-08-30 从轮询改聚焦事件驱动，消除 200ms 延迟）。
    /// 43 药方页从格子条目拿药方 ID；44 炼丹主页固定按钮无条目，读页面级 RecipeDetail.RecipeId。</summary>
    public static void NotifyCellFocus(UUserWidget cell)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            var cn = topPage.GetType().Name;
            if (cn != "UIMedicineRecipe" && cn != "UIAlchemy") return;
            if (!_active) TryStart();

            // 43 药方页：CurEntryItemObj → DSRoleItem.ItemId（与行囊/商店同款，时序零风险）
            int recipeId = BagItemTracker.TryGetIdFromDataStore(
                BagItemTracker.TryGetEntryDataStore(cell));
            // 44 炼丹主页：固定按钮无条目，退读页面级 RecipeId
            if (recipeId <= 0)
            {
                var pageDs = ReflectCache.FieldValue(topPage, "DataStore");
                var rd = pageDs == null ? null : ReflectCache.FieldValue(pageDs, "RecipeDetail");
                recipeId = ReadBiPropInt(ReadField(rd, "RecipeId")) ?? 0;
            }
            if (recipeId <= 0) return;

            // 打开瞬间吞首个聚焦（页面名"炼丹"已播），此后只播变化
            if (_lastRecipeId < 0) { _lastRecipeId = recipeId; return; }
            if (recipeId == _lastRecipeId) return;
            _lastRecipeId = recipeId;

            var name = ResolveMedicineName(recipeId);
            if (string.IsNullOrEmpty(name)) return;

            // 行列播报（2026-08-30 新增）：仅人间丹药（43 药方页）GSTileView 网格。
            // 天上仙丹（44）固定按钮无条目对象，LocateFocusedIn 定位不到，跳过不报行列。
            string? posText = null;
            if (cn == "UIMedicineRecipe")
            {
                var pos = BagGridLocator.LocateFocusedIn(cell, "DSMedicineRecipe");
                if (pos != null)
                    posText = $"{pos.Value.Row}行{pos.Value.Col}格，共{pos.Value.Cols}格";
            }

            var hint = ReadLockHint(recipeId);
            var text = name;
            if (posText != null) text += $"，{posText}";
            if (hint != null) text += $"，{hint}";
            A11yLog.Info($"[Alchemy] 格子(聚焦): {text} (recipeId={recipeId})");
            OnAnnounce?.Invoke(text!);
        }
        catch { }
    }

    /// <summary>天上仙丹（44 炼丹主页）格子聚焦入口（2026-08-30，聚焦事件驱动）。
    /// 由 H_AlchemyElixirFocus 钩 UIAlchemy.OnGSButtonFocused(DSRoleItem) 调用，
    /// 直接拿游戏聚焦回调里的 DSRoleItem.ItemId（= 药方 ID），零反射零轮询。
    /// 与 43 药方页共用 _lastRecipeId 基线（两页不同时在顶，天然防重复播报）。</summary>
    public static void NotifyElixirFocus(int recipeId)
    {
        try
        {
            if (recipeId <= 0) return;
            if (!_active) TryStart();   // 聚焦先于页面激活事件时兜底启动
            if (_lastRecipeId < 0) { _lastRecipeId = recipeId; return; }   // 打开首个吞掉（"炼丹"已播）
            if (recipeId == _lastRecipeId) return;
            _lastRecipeId = recipeId;

            var name = ResolveMedicineName(recipeId);
            if (string.IsNullOrEmpty(name)) return;

            var hint = ReadLockHint(recipeId);
            var text = hint == null ? name : $"{name}，{hint}";
            A11yLog.Info($"[Alchemy] 天上仙丹(聚焦): {text} (recipeId={recipeId})");
            OnAnnounce?.Invoke(text!);
        }
        catch { }
    }

    /// <summary>炼丹成功后的"生命上限+30点"展示：读炼丹页内部 VIDropSpecial 视图的 AlchemyTxt。
    /// 该视图是炼丹页(44)内部展示态（EnDropSpecailShowType.Alchemy），不走 Evt_UIActived，
    /// PopupSpeaker 遍历不到——此前一直漏播（2026-09-04 排查实锤）。
    ///
    /// 2026-10-10 性能改造：原来靠 200ms 轮询读 <c>IsShow</c>（一个 private bool 字段，
    /// 没有 prop 也没有事件）。改成钩 <c>VIDropSpecial.UpdateContent()</c> 后置——
    /// 正文正是在那里写进 <c>AlchemyTxt</c>（_decomp-b1ui\B1UI.GSUI\VIDropSpecial.cs:549/619，
    /// 调用者 DoAlchemyShowIn :317 / DoRefreshContent :453），所以"内容刚写完"就是通知时刻。
    /// 轮询里那两句历史结论照留：不能用 ItemDataList.Count&gt;0 当信号（UpdateContent 末尾
    /// 立刻 RemoveAt(0)，那一两帧抓不到）；防重也不能只比文本（同一炉连做两次同样加成要各念一遍）。</summary>
    public static void NotifyDropSpecialContent(object? view)
    {
        try
        {
            if (view == null || !_active) return;

            // 展示中信号：IsShow（TickShow 置 true，玩家确认/超时 DoShowOut 置 false）
            var isShowVal = ReflectCache.FieldValue(view, "IsShow");
            if (!(isShowVal is bool isShow && isShow)) return;

            // 读 AlchemyTxt（URichTextBlock，GetText 返回富文本，含 <Alchemy_Desc_KW> 标签）
            var txt = ReflectCache.FieldValue(view, "AlchemyTxt");
            if (txt == null) return;
            var raw = ReadRichTextReflect(txt);   // 直接反射读，不判类型不判 IsValidLowLevel
            if (string.IsNullOrEmpty(raw)) return;

            var text = B1WidgetResolvers.CleanRichText(raw);   // 剥标签 → "生命上限+30点"
            if (string.IsNullOrEmpty(text)) return;
            // 防重：同一次展示里 UpdateContent 可能被调两次（首次展示 + 队列刷新）→ 1.5 秒内同文本只念一遍；
            // 隔久了出现同样文本（又炼了一炉）必须再念。
            if (text == _lastAlchemyAttrText && Environment.TickCount - _lastAttrAnnounceTick < 1500) return;
            _lastAlchemyAttrText = text;
            _lastAttrAnnounceTick = Environment.TickCount;   // 记录，供 TryStart 判断

            A11yLog.Info($"[Alchemy] 属性提升: {text}");
            OnAnnounce?.Invoke($"{text}，确定键关闭");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Alchemy] 属性提升检测异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>直接反射读文本控件（不判 UWidget 类型、不判 IsValidLowLevel——
    /// 游戏 UI 对象 IsValidLowLevel 恒 false、URichTextBlock 非 UTextBlock，类型判断式读法恒落空）。
    /// 链路：GetText → Text 属性 → Content 字段（GSRichScaleText 文本在 Content）。</summary>
    static string? ReadRichTextReflect(object txt)
    {
        try
        {
            var m = txt.GetType().GetMethod("GetText", Type.EmptyTypes);   // 指定无参，避免重载歧义
            var s = m?.Invoke(txt, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            var prop = ReflectCache.Prop(txt.GetType(), "Text");
            s = prop?.GetValue(txt)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;

            var cv = ReflectCache.FieldValue(txt, "Content");
            s = cv?.ToString();
            if (!string.IsNullOrEmpty(s) && s != "None") return s;
        }
        catch { }
        return null;
    }

    /// <summary>确认子页播报：数量+上限+材料+灵蕴。触发 = CanInput / ItemId / Num 三支 prop 通知
    /// （2026-10-10 起，不再是每 200ms 读一次）。</summary>
    static void AnnounceConfirm()
    {
        try
        {
            var confirm = _confirm;
            if (confirm == null) return;

            int itemId = ReadBiPropInt(ReadField(confirm, "ItemId")) ?? 0;
            // 数量选择器：DSQuanController（Num=当前数量 / MaxNum=上限）
            var qs = ReadField(confirm, "QuantitySelector");
            int num = ReadBiPropInt(ReadField(qs, "Num")) ?? 0;
            int max = ReadBiPropInt(ReadField(qs, "MaxNum")) ?? 0;

            bool opened = _lastConfirmItemId <= 0;
            bool changed = itemId != _lastConfirmItemId || num != _lastConfirmNum;

            if (!opened && !changed) return;
            // 打开瞬间数量可能还没初始化：挂一支<b>一次性</b> 600ms 延时（原为 3×200ms 等 3 拍），
            // 到点按当时的值念。每次打开只等一次——无限等会吃掉跳格子后的即时播报（2026-08-18）。
            if (opened && num <= 0 && itemId > 0 && !_readyWaitedOnce)
            {
                _readyWaitedOnce = true;
                ScheduleReadyAnnounce();
                return;
            }
            _readyWaitedOnce = false;
            _lastConfirmItemId = itemId;
            _lastConfirmNum = num;

            var name = ResolveMedicineName(itemId);
            if (string.IsNullOrEmpty(name)) return;

            var parts = new List<string> { $"炼制{name}" };
            if (num > 0)
                parts.Add(max > 0 ? $"数量{num}，最多{max}" : $"数量{num}");

            // 材料（CostItems：GSUIBiList&lt;DSCostItem&gt;，ItemId/CostNum/OwnNum/IsEnough）
            var costText = ReadCostTexts(confirm);
            if (!string.IsNullOrEmpty(costText)) parts.Add(costText!);
            // 灵蕴（MoneyCostItem：RealCostNum=总费用 / OwnNum=持有 / IsEnough）
            var moneyText = ReadMoneyText(confirm);
            if (!string.IsNullOrEmpty(moneyText)) parts.Add(moneyText!);

            if (parts.Count > 0)
            {
                var text = string.Join("。", parts);
                A11yLog.Info($"[Alchemy] 确认子页: {text} (itemId={itemId} num={num} max={max})");
                OnAnnounce?.Invoke(text);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Alchemy] 确认子页读取异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>子页刚打开、数量还没就绪时的一次性延时（不是周期表）：到点按当时的值念一次。</summary>
    static void ScheduleReadyAnnounce()
    {
        try { _readyTimer?.Dispose(); } catch { }
        _readyTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    if (!_active) return;
                    AnnounceConfirm();
                });
            }
            catch { }
        }, null, ConfirmReadyWaitMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>Y 键：当前选中药方/炼丹综合描述（成品名/品质/描述/材料/灵蕴/成功率）。</summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            var cn = topPage.GetType().Name;
            if (cn != "UIMedicineRecipe" && cn != "UIAlchemy") return null;
            A11yLog.Info($"[Alchemy] Y键详情请求: {cn}");

            var ds = ReflectCache.FieldValue(topPage, "DataStore");
            if (ds == null) return null;

            // 确认子页打开时：完整详情（名字/品质/功效/材料/灵蕴与列表态同）+ 数量/上限
            // （信号同轮询：TargetRecipeItem.CanInput，2026-08-18 修复）
            var confirm = ReflectCache.FieldValue(ds, "TargetRecipeItem");
            bool confirmOpen = confirm != null && ReadBoolProp(ReadField(confirm, "CanInput"));
            int confirmItemId = confirm == null ? 0 : (ReadBiPropInt(ReadField(confirm, "ItemId")) ?? 0);
            if (confirmOpen && confirmItemId > 0)
            {
                var sub = BuildRecipeDescription(ds, confirm);
                if (sub != null)
                {
                    var qs = ReadField(confirm, "QuantitySelector");
                    int num = ReadBiPropInt(ReadField(qs, "Num")) ?? 0;
                    int max = ReadBiPropInt(ReadField(qs, "MaxNum")) ?? 0;
                    if (num > 0)
                        sub.Insert(1, max > 0 ? $"数量{num}，最多{max}" : $"数量{num}");
                    A11yLog.Info($"[Alchemy] Y键详情(子页): {string.Join("。", sub)} (itemId={confirmItemId})");
                    return string.Join("。", sub);
                }
            }

            // 列表态：RecipeDetail → 药方数据表（成品名/品质/描述/材料/灵蕴/成功率）
            var listDesc = BuildRecipeDescription(ds, null);
            if (listDesc == null) return null;
            var text = string.Join("。", listDesc);
            A11yLog.Info($"[Alchemy] Y键详情: {text} (列表态)");
            return text;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Alchemy] Y键详情异常: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>丹方综合描述（列表态/子页共用的正文）：成品名/品质/功效/成功率/材料/灵蕴。
    /// confirm 传 TargetRecipeItem 时材料/灵蕴优先读其实时数据（与 RecipeDetail 同源）。</summary>
    static List<string>? BuildRecipeDescription(object ds, object? confirm)
    {
        try
        {
            var rd = ReflectCache.FieldValue(ds, "RecipeDetail");
            int recipeId = ReadBiPropInt(ReadField(rd, "RecipeId")) ?? 0;
            if (recipeId <= 0) return null;

            var recipe = GameDBRuntime.GetItemRecipeDesc(recipeId);
            if (recipe == null) return null;

            var parts = new List<string>();

            // 成品药（ItemRecipeDesc.TargetItem → ItemDesc：Name/Quality/EffectDesc）
            int targetId = ReadTargetItemId(recipe);
            var target = targetId > 0 ? GameDBRuntime.GetItemDesc(targetId) : null;
            var name2 = targetId > 0 ? BagItemTracker.ResolveItemName(targetId) : null;
            if (!string.IsNullOrEmpty(name2)) parts.Add(name2!);

            var tier = ResolveItemTier(target);
            if (!string.IsNullOrEmpty(tier)) parts.Add(tier!);

            // 功效（用户要求 Y 键必须播功效；2026-08-18：此前被子页误判吞掉，列表态未走到）
            var desc = target != null
                ? B1WidgetResolvers.CleanEquipName(target.EffectDesc)
                : null;
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);

            // 成功率（successRate_ 裸字段）
            int rate = ReadFieldInt(recipe, "successRate_");
            if (rate > 0 && rate < 100) parts.Add($"成功率{rate}%");

            // 材料（优先实时数据：持有/不足；兜底数据表 MaterialList）
            // confirm 子页 → CostItems；否则 RecipeDetail.MaterialList；再兜底数据表
            var matText = (confirm != null ? ReadCostTexts(confirm) : null)
                ?? ReadRecipeMaterials(rd)
                ?? ReadTableMaterials(recipe);
            if (!string.IsNullOrEmpty(matText)) parts.Add(matText!);

            // 灵蕴（实时 MoneyCostItem；兜底 CostMoney）。
            // 2026-08-18：需求为 0（炼丹多数只耗材料不耗灵蕴）时不播"灵蕴（已有X）"误导
            var moneyText2 = (confirm != null ? ReadMoneyText(confirm) : null)
                ?? ReadMoneyText(rd);
            if (string.IsNullOrEmpty(moneyText2))
            {
                int costMoney = ReadFieldInt(recipe, "costMoney_");
                if (costMoney > 0) moneyText2 = $"灵蕴{costMoney}";
            }
            if (!string.IsNullOrEmpty(moneyText2)) parts.Add(moneyText2!);

            // 灰色（不可炼制）提示（2026-08-18）：CalCanRefiningNum 权威判定 + 细分原因
            var lockHint = ReadLockHint(recipeId);
            if (lockHint != null) parts.Add(lockHint!);

            return parts.Count > 0 ? parts : null;
        }
        catch { return null; }
    }

    /// <summary>材料文本（确认子页 CostItems / RecipeDetail.MaterialList 通用）：
    /// "需要：甘草2个（已有4，不足），灵蕴300（已有200，不足）"。</summary>
    static string? ReadCostTexts(object? holder)
    {
        try
        {
            var list = ReadField(holder, "CostItems");
            var valueList = ReflectCache.PropValue(list, "ValueList") as System.Collections.IList;
            if (valueList == null || valueList.Count == 0)
            {
                // 兜底：DSRecipeDetail.MaterialList（GSUIBiList 同构）
                list = ReadField(holder, "MaterialList");
                valueList = ReflectCache.PropValue(list, "ValueList") as System.Collections.IList;
            }
            if (valueList == null || valueList.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in valueList)
            {
                if (c == null) continue;
                if (!ReadBoolProp(ReadField(c, "CanVisable"))) continue;   // 跳过隐藏条目
                int itemId = ReadBiPropInt(ReadField(c, "ItemId")) ?? 0;
                int cost = ReadBiPropInt(ReadField(c, "CostNum")) ?? 0;
                int own = ReadBiPropInt(ReadField(c, "OwnNum")) ?? 0;
                if (itemId <= 0 || cost <= 0) continue;
                var matName = itemId == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(itemId);
                if (string.IsNullOrEmpty(matName)) continue;
                var s = own > 0 ? $"{matName}{cost}个（已有{own}）" : $"{matName}{cost}个";
                if (!ReadBoolProp(ReadField(c, "IsEnough"))) s += "，不足";
                parts.Add(s);
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>灵蕴文本（MoneyCostItem：CostNum/RealCostNum=需求，OwnNum=持有，IsEnough）。
    /// 2026-08-18 修复：需求为 0（炼丹多数只耗材料不耗灵蕴）时不播"灵蕴（已有X）"——
    /// 只有持有没有需求会误导玩家以为要花灵蕴。</summary>
    static string? ReadMoneyText(object? holder)
    {
        try
        {
            var money = ReadField(holder, "MoneyCostItem");
            if (money == null) return null;
            int cost = ReadBiPropInt(ReadField(money, "RealCostNum")) ?? 0;
            if (cost <= 0) cost = ReadBiPropInt(ReadField(money, "CostNum")) ?? 0;
            int own = ReadBiPropInt(ReadField(money, "OwnNum")) ?? 0;
            if (cost <= 0) return null;   // 需求为 0：丹药不耗灵蕴，不播
            var s = $"灵蕴{cost}";
            if (own > 0) s += $"（已有{own}）";
            if (!ReadBoolProp(ReadField(money, "IsEnough"))) s += "，不足";
            return s;
        }
        catch { return null; }
    }

    /// <summary>RecipeDetail.MaterialList 材料文本（实时持有数/不足，2026-08-18 权威判定源）。</summary>
    static string? ReadRecipeMaterials(object? rd)
    {
        try
        {
            var list = ReadField(rd, "MaterialList");
            var valueList = ReflectCache.PropValue(list, "ValueList") as System.Collections.IList;
            if (valueList == null || valueList.Count == 0) return null;

            var parts = new List<string>();
            foreach (var c in valueList)
            {
                if (c == null) continue;
                if (!ReadBoolProp(ReadField(c, "CanVisable"))) continue;   // 跳过隐藏条目（复用条目）
                int itemId = ReadBiPropInt(ReadField(c, "ItemId")) ?? 0;
                int cost = ReadBiPropInt(ReadField(c, "CostNum")) ?? 0;
                int own = ReadBiPropInt(ReadField(c, "OwnNum")) ?? 0;
                if (itemId <= 0 || cost <= 0) continue;
                var matName = itemId == 1002 ? "灵蕴" : BagItemTracker.ResolveItemName(itemId);
                if (string.IsNullOrEmpty(matName)) continue;
                var s = own > 0 ? $"{matName}{cost}个（已有{own}）" : $"{matName}{cost}个";
                if (!ReadBoolProp(ReadField(c, "IsEnough"))) s += "，不足";
                parts.Add(s);
            }
            return parts.Count > 0 ? "需要：" + string.Join("，", parts) : null;
        }
        catch { return null; }
    }

    /// <summary>药方数据表材料兜底（ItemRecipeDesc.MaterialList：ItemOne Id+Num 裸字段）。</summary>
    static string? ReadTableMaterials(object? recipe)
    {
        try
        {
            var list = ReadField(recipe, "materialList_") as System.Collections.IList;
            if (list == null || list.Count == 0) return null;
            var parts = new List<string>();
            foreach (var c in list)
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

    /// <summary>
    /// 当前药方是否灰色（不可炼制）及原因（2026-08-18 反编译实锤）：
    /// 权威判定 = PlayerBag.CalCanRefiningNum(recipeId)（UIAlchemy.OnUpdateItemStat 用它驱动
    /// BUI_Button.SwitchButtonStat，ButtonStat.Lock=灰）。返回 0 = 不可炼制。
    /// 细分原因（ShowWarningTips 同源数据链路）：
    /// - 材料不足：CalcRecipeCostItem 材料需要数 &gt; 持有数
    /// - 灵蕴不足：CostMoney &gt; 持有灵蕴（MoneyType.Spirit=1）
    /// - 无法炼制：以上都够但仍不可炼（如目标携带上限满，CarryMax 链路）
    /// null = 可炼制。
    /// </summary>
    static string? ReadLockHint(int recipeId)
    {
        try
        {
            if (CalcCanRefiningNum(recipeId) > 0) return null;

            // 细分原因（游戏自身判定链路，不自行猜测）
            var recipe = GameDBRuntime.GetItemRecipeDesc(recipeId);
            if (recipe == null) return "不可炼制";
            var bag = GSG.GamePlayer?.BagHelper;

            // 材料不足：CalcRecipeCostItem(recipeId, 1) → 每项需要的 Id+Num vs 持有
            var costItems = GameDBRuntime.CalcRecipeCostItem(recipeId, 1);
            if (costItems != null)
            {
                foreach (var c in costItems)
                {
                    if (c == null) continue;
                    int id = GetFieldInt(c, "id_");
                    int num = GetFieldInt(c, "num_");
                    long own = bag == null ? 0 : bag.GetBagItemNum(id);
                    if (id > 0 && num > 0 && own < num) return "材料不足，不可炼制";
                }
            }

            // 灵蕴不足：ItemRecipeDesc.CostMoney vs 持有灵蕴
            int costMoney = GetFieldInt(recipe, "costMoney_");
            if (costMoney > 0)
            {
                long ownMoney = bag == null ? 0 : bag.GetBagMoneyNum(ResB1.MoneyType.Spirit);
                if (ownMoney < costMoney) return "灵蕴不足，不可炼制";
            }

            return "不可炼制";
        }
        catch { return "不可炼制"; }
    }

    /// <summary>可炼制数量：GSG.GamePlayer.BagHelper.CalCanRefiningNum(recipeId)。
    /// 0 = 不可炼制（灰色）。异常/无玩家时返回 0。</summary>
    static int CalcCanRefiningNum(int recipeId)
    {
        try
        {
            var bag = GSG.GamePlayer?.BagHelper;
            if (bag == null || recipeId <= 0) return 0;
            return bag.CalCanRefiningNum(recipeId);
        }
        catch { return 0; }
    }

    static int GetFieldInt(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            return v is int i ? i : 0;
        }
        catch { return 0; }
    }

    /// <summary>成品药 ID：ItemRecipeDesc.TargetItem（ItemOne：id_ 裸字段）。</summary>
    static int ReadTargetItemId(object recipe)
    {
        var t = ReadField(recipe, "targetItem_");
        return ReadFieldInt(t, "id_");
    }

    /// <summary>成品药名：药方 ID → GetItemRecipeDesc → TargetItem → GetItemDesc.Name。
    /// UI 详情报标题的同一数据链路（VIRecipeDetail.OnChangeTargetRecipeItem 实锤）。
    /// 药方 ID（ItemRecipeDesc 表 id）≠ 物品 ID，必须先解药方表；表查不到再直接当物品名试。</summary>
    static string? ResolveMedicineName(int itemId)
    {
        try
        {
            if (itemId <= 0) return null;
            var recipe = GameDBRuntime.GetItemRecipeDesc(itemId);
            if (recipe != null)
            {
                int targetId = ReadTargetItemId(recipe);
                if (targetId > 0)
                {
                    var n = BagItemTracker.ResolveItemName(targetId);
                    if (!string.IsNullOrEmpty(n)) return n;
                }
            }
            // 兜底：直接当物品 ID 试（部分场景药方 ID=物品 ID）
            return BagItemTracker.ResolveItemName(itemId);
        }
        catch { return null; }
    }

    /// <summary>ItemDesc → 品质中文（与 NpcInteractAnnouncer.ResolveItemTier 同款映射）。</summary>
    static string? ResolveItemTier(object? item)
    {
        try
        {
            if (item == null) return null;
            var q = Convert.ToInt32(ReflectCache.PropValue(item, "Quality"));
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

    // ── 反射工具 ──

    static object? ReadField(object? obj, string name)
        => ReflectCache.FieldValue(obj, name);

    static int ReadFieldInt(object? obj, string name)
    {
        try
        {
            var v = ReadField(obj, name);
            return v is int i ? i : 0;
        }
        catch { return 0; }
    }

    static bool ReadBoolProp(object? prop)
    {
        if (prop == null) return false;
        try
        {
            var v = ReflectCache.BiPropValue(prop);
            if (v is bool b) return b;
            if (v is int i) return i == 1;
        }
        catch { return false; }
        return false;
    }

    /// <summary>GSUIBiProp`1 包装取值（Value 属性 → MValue 字段；bool/int 通用，句柄走 ReflectCache）。</summary>
    static int? ReadBiPropInt(object? prop)
    {
        if (prop == null) return null;
        try
        {
            var v = ReflectCache.BiPropValue(prop);
            if (v is int i) return i;
            if (v is bool b) return b ? 1 : 0;
            return null;
        }
        catch { return null; }
    }
}