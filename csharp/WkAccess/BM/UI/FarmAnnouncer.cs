using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 种植页（UIFarm / EnPageID.Farm=63）朗读。
///
/// 2026-09-10 首版「盲写」：该页此前从未适配（docs/开发进度-交易页面可用状态.md
/// 当时以"槽位种地，性质不同"排除；用户 2026-09-10 实机多次打开（00:36/01:38/01:42
/// 日志"未知页面激活 Farm (ID=63)"）确认需要朗读，立项适配）。
///
/// 沿用装备铸造页 v2 架构（商店 08-27 同款）：
/// 1. 打开页面不立即播页名——格子有自动聚焦则首格内容先声；无任何格子聚焦事件时
///    700ms 后补播"种植"（_openTick 窗口 + 聚焦取消制）。
/// 2. 格子朗读走聚焦事件驱动：BUI_Button.OnAddedToFocusPath → NotifyCellFocus：
///    CurEntryItemObj(UserObjectListEntryParams).DataStore 读物品 ID，
///    TileView.GetIndexForItem/GetColumnNum 读权威行列 → "名，X行Y格，共Z格"。
/// 3. Y 键：选中格的物品名+物品表描述（GetItemDesc 链路）。
///
/// 结构未知（首次盲写）：打开首屏打「结构自检」日志 dump UIFarm 字段/DataStore/
/// TileView 与聚焦格子控件类名，实测后按真实结构修正。
/// </summary>
public static class FarmAnnouncer
{
    /// <summary>种植播报触发（A11yMod 层订阅朗读）。</summary>
    public static event Action<string>? OnAnnounce;

    static bool _active;
    static bool _structureDumped;      // 结构自检每个 mod 会话只打一次
    static bool _openAnnounced;        // 开页"种植"是否已处理（聚焦取消制）
    static int _openTick;              // 打开时刻（页名补播计时基准）
    static int _pollTick;
    static int _lastFocusTick;         // 最近一次格子聚焦事件时刻
    static int _focusedItemId = -1;    // 最近聚焦格子物品 ID（Y 键详情用）
    static object? _focusedGoods;
    static string? _labelOverride;     // 网格外特殊焦点（如"长按收集全部药材"钮）标签（Y 键读）
    static int _lastCellKey = -1;      // 最近播报的格子去重键
    static int _lastCellAnnounceTick;
    static bool _cellClassLogged;      // 格子控件类名只记一次
    static System.Threading.Timer? _timer;
    const int PollIntervalMs = 100;
    const int OpenNameDelayMs = 700;   // 无格子聚焦事件时补播"种植"的窗口
    const int FallbackSilentMs = 900;

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>页面激活通知（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId == EnPageID.Farm) TryStart();
        else if (_active) StopListening();
    }

    /// <summary>停止监听并释放定时器（mod 重载/卸载时调用）。</summary>
    public static void Stop()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    static void StopListening()
    {
        _active = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>外部轮询（SceneMonitor.OnTick 兜底调用，热重载后事件通道缺失时补启动）。</summary>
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

            bool isFarm = topPage.GetType().Name == "UIFarm";
            if (!_active && isFarm) TryStart();
            if (!_active) return;

            if (!isFarm)
            {
                StopListening();
                return;
            }

            PollOnce(topPage);
        }
        catch { }
    }

    static void TryStart()
    {
        if (_active) return;
        _active = true;
        _openAnnounced = false;
        _openTick = Environment.TickCount;
        _lastFocusTick = 0;
        _lastCellKey = -1;
        _focusedItemId = -1;
        _focusedGoods = null;
        _labelOverride = null;
        A11yLog.Info("[Farm] 种植页监听启动");
        if (_timer == null)
        {
            _timer = new System.Threading.Timer(_ =>
            {
                try
                {
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_active) return;
                        var topPage = GSG.UIMgr?.GetStackTopUIPage();
                        if (topPage == null) { StopListening(); return; }
                        if (topPage.GetType().Name != "UIFarm") { StopListening(); return; }
                        PollOnce(topPage);
                    });
                }
                catch { }
            }, null, PollIntervalMs, PollIntervalMs);
        }
    }

    /// <summary>轮询体：结构自检（会话首次）+ 无聚焦时的开页名补播"种植"。</summary>
    static void PollOnce(GSUIPage topPage)
    {
        try
        {
            if (Environment.TickCount - _pollTick < PollIntervalMs) return;
            _pollTick = Environment.TickCount;

            if (!_structureDumped)
            {
                _structureDumped = true;
                DumpStructure(topPage);
            }
            if (_openAnnounced) return;

            int now = Environment.TickCount;
            // 有格子聚焦事件（首格自动聚焦）→ 格子内容先声，页名让位
            if (_lastFocusTick > 0 && now - _lastFocusTick < FallbackSilentMs)
            {
                _openAnnounced = true;
                return;
            }
            if (now - _openTick < OpenNameDelayMs) return;
            _openAnnounced = true;
            A11yLog.Info("[Farm] 种植页打开（无聚焦，补播页名）");
            OnAnnounce?.Invoke("种植");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Farm] 轮询异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 格子聚焦入口（BUI_Button.OnAddedToFocusPath patch 调用，2026-09-10 商店同款方案）：
    /// 聚焦即播"名，X行Y格，共Z格"（空位播"空，X行Y格，共Z格"）。
    /// </summary>
    public static void NotifyCellFocus(UnrealEngine.UMG.UUserWidget cell)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;
            if (topPage.GetType().Name != "UIFarm") return;
            if (!_active) TryStart();
            _lastFocusTick = Environment.TickCount;
            if (_openAnnounced) { /* 页名窗口已过/已让位 */ }

            // 条目对象 → 物品数据（与商店同款链路：CurEntryItemObj(UserObjectListEntryParams).DataStore）
            object? entry = null;
            try
            {
                entry = cell.GetType().GetField("CurEntryItemObj",
                    _flags | System.Reflection.BindingFlags.FlattenHierarchy)?.GetValue(cell);
            }
            catch { }
            object? goods = null;
            try { goods = entry?.GetType().GetField("DataStore", _flags)?.GetValue(entry); } catch { }
            int itemId = ReadCellItemId(goods);

            _focusedItemId = itemId;
            _focusedGoods = goods;

            // 格子控件/条目结构留痕（盲写首版，各记一次）
            if (!_cellClassLogged)
            {
                _cellClassLogged = true;
                A11yLog.Info($"[Farm] 格子结构: 控件={cell.GetType().Name} entry={entry?.GetType().Name ?? "null"} " +
                    $"goods={goods?.GetType().Name ?? "null"} itemId={itemId}");
            }

            // 行列：TileView.GetIndexForItem(条目对象) 权威索引 + GetColumnNum（商店同款）
            string? posText = null;
            var pos = GetCellGridPos(topPage, entry);
            if (pos != null) posText = $"{pos.Value.Row}行{pos.Value.Col}格，共{pos.Value.Cols}格";

            if (itemId <= 0)
            {
                string cellText;
                int key;
                if (pos != null)
                {
                    // 田格空位 → "空，X行Y格，共Z格"
                    key = (pos.Value.Cols * 100 + pos.Value.Row) * 100 + pos.Value.Col;
                    cellText = $"空，{posText}";
                }
                else
                {
                    // 网格外的特殊焦点（2026-09-10 实测：长按"收集全部药材"钮，
                    // 控件=BUI_ButtonLongPressV2，页面字段 BICollectLongPress/LongButtonTxt）：
                    // 无物品无网格位，读按钮标签，别再报"空"
                    key = -2;
                    cellText = ResolveSpecialLabel(topPage, cell) ?? "空";
                }
                if (SameCellAsLast(key, 0)) return;
                A11yLog.Info($"[Farm] 空格(聚焦): {cellText}");
                OnAnnounce?.Invoke(cellText);
                return;
            }

            var name = ResolveCellName(itemId);
            if (string.IsNullOrEmpty(name))
            {
                A11yLog.Info($"[Farm] 格子无名: itemId={itemId}（goods={goods?.GetType().Name ?? "null"}）");
                return;
            }

            int cellKey = pos == null ? itemId : (pos.Value.Cols * 100 + pos.Value.Row) * 100 + pos.Value.Col;
            if (SameCellAsLast(cellKey, itemId)) return;

            var text = name!;
            if (posText != null) text += $"，{posText}";
            A11yLog.Info($"[Farm] 格子(聚焦): {text}");
            OnAnnounce?.Invoke(text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Farm] 聚焦处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>网格外特殊焦点标签（2026-09-10）：优先页面字段 LongButtonTxt（UTextBlock），
    /// 读不到退回聚焦控件文本提取。结果缓存供 Y 键。</summary>
    static string? ResolveSpecialLabel(GSUIPage topPage, UnrealEngine.UMG.UUserWidget cell)
    {
        string? label = null;
        try
        {
            var t = ReadFieldText(topPage, "LongButtonTxt");
            if (!string.IsNullOrWhiteSpace(t)) label = t;
        }
        catch { }
        if (string.IsNullOrWhiteSpace(label))
        {
            try
            {
                var ex = UIScreenTextProvider.Extract(cell);
                if (!string.IsNullOrWhiteSpace(ex)) label = ex.Trim();
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(label)) return null;
        _labelOverride = label;
        return label;
    }

    /// <summary>页面字段文本（UTextBlock.GetText，多处同款实现）。</summary>
    static string? ReadFieldText(object owner, string name)
    {
        try
        {
            var v = owner.GetType().GetField(name, _flags)?.GetValue(owner);
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
        }
        catch { }
        return null;
    }

    /// <summary>同一格子去重（1.5s 内同键不重播；重开页面键已复位）。</summary>
    static bool SameCellAsLast(int key, int itemId)
    {
        int now = Environment.TickCount;
        if (_lastCellKey == key && now - _lastCellAnnounceTick < 1500) return true;
        _lastCellKey = key;
        _lastCellAnnounceTick = now;
        return false;
    }

    /// <summary>
    /// 当前格子详情（Y 键调用）：物品名+物品表描述（GetItemDesc 链路）。
    /// 种植页字段结构未明，首版不含生长状态/天数（结构自检后按需补）。
    /// </summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UIFarm") return null;
            if (_focusedItemId <= 0) return _labelOverride;   // 特殊钮（收集全部等）读按钮标签

            var name = ResolveCellName(_focusedItemId);
            if (string.IsNullOrEmpty(name)) return null;

            var parts = new List<string> { name! };
            try
            {
                var item = GameDBRuntime.GetItemDesc(_focusedItemId);
                var desc = item == null ? null
                    : B1WidgetResolvers.ResolveFText(item.EffectDesc);
                if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
            }
            catch { }
            return string.Join("。", parts);
        }
        catch { return null; }
    }

    /// <summary>结构自检（2026-09-10 盲写首版）：dump UIFarm 字段/TileView/DataStore，
    /// 一次进页留痕，下一轮按真实结构修正。</summary>
    static void DumpStructure(GSUIPage topPage)
    {
        try
        {
            var pf = topPage.GetType().GetFields(_flags);
            var tiles = new List<string>();
            foreach (var f in pf)
            {
                if (f.FieldType.Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) >= 0)
                    tiles.Add($"{f.Name}:{f.FieldType.Name}");
            }
            var names = pf.Length > 80
                ? string.Join(",", pf.Take(80).Select(f => f.Name)) + ",…"
                : string.Join(",", pf.Select(f => f.Name));
            A11yLog.Info($"[Farm] 结构自检: 页面={topPage.GetType().Name} 字段[{pf.Length}]: {names}" +
                (tiles.Count > 0 ? $" | TileView字段: {string.Join(",", tiles)}" : " | 无顶层TileView字段"));

            var ds = ReadField(topPage, "DataStore");
            if (ds != null)
            {
                var df = ds.GetType().GetFields(_flags);
                var dnames = df.Length > 40
                    ? string.Join(",", df.Take(40).Select(f => f.Name)) + ",…"
                    : string.Join(",", df.Select(f => f.Name));
                A11yLog.Info($"[Farm] 结构自检: DataStore={ds.GetType().Name} 字段[{df.Length}]: {dnames}");
            }
            else
            {
                A11yLog.Info("[Farm] 结构自检: UIFarm 无 DataStore 字段");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Farm] 结构自检异常: {ex.GetType().Name}: {ex.Message}");
        }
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

    /// <summary>格子条目 DataStore → 物品 ID（EquipId/GoodsId/ItemId 族，BiProp 或裸 int）。</summary>
    static int ReadCellItemId(object? goods)
    {
        if (goods == null) return 0;
        foreach (var field in new[] { "EquipId", "_EquipId", "GoodsId", "ItemId", "_ItemId", "ItemResID" })
        {
            var v = ReadBiPropInt(ReadField(goods, field));
            if (v.HasValue && v.Value > 0) return v.Value;
            var raw = ReadField(goods, field);
            if (raw is int i && i > 0) return i;
        }
        return 0;
    }

    /// <summary>物品名（物品表优先，装备表兜底）。</summary>
    static string? ResolveCellName(int id)
    {
        if (id <= 0) return null;
        try
        {
            var item = BagItemTracker.ResolveItemName(id);
            if (!string.IsNullOrEmpty(item)) return item;
            return BagItemTracker.ResolveEquipName(id);
        }
        catch { return null; }
    }

    /// <summary>当前聚焦格子行列：TileView.GetIndexForItem(条目对象) 权威索引（商店 2026-08-27
    /// 反编译同款）；列数 GetColumnNum。定位不到返回 null（调用方不加行列）。</summary>
    static (int Row, int Col, int Cols)? GetCellGridPos(GSUIPage topPage, object? entry)
    {
        try
        {
            if (entry == null) return null;
            object? tv = null;
            foreach (var f in topPage.GetType().GetFields(_flags))
            {
                object? v = null;
                try { v = f.GetValue(topPage); } catch { continue; }
                if (v == null) continue;
                if (v.GetType().Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) < 0) continue;
                tv = v;
                break;
            }
            if (tv == null) return null;
            int? cols = null;
            var cm = tv.GetType().GetMethod("GetColumnNum", Type.EmptyTypes);
            if (cm != null) { try { cols = Convert.ToInt32(cm.Invoke(tv, null)); } catch { } }
            if (!cols.HasValue || cols.Value <= 0) return null;
            int idx = -1;
            var bf = _flags | System.Reflection.BindingFlags.FlattenHierarchy;
            foreach (var m in tv.GetType().GetMethods(bf))
            {
                if (m.Name != "GetIndexForItem" || m.GetParameters().Length != 1) continue;
                try
                {
                    var r = m.Invoke(tv, new[] { entry });
                    if (r is int i && i >= 0) idx = i;
                }
                catch { }
                break;
            }
            if (idx < 0)
            {
                var giam = tv.GetType().GetMethod("GetItemAt", new[] { typeof(int) });
                if (giam != null)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        object? o = null;
                        try { o = giam.Invoke(tv, new object[] { i }); } catch { break; }
                        if (ReferenceEquals(o, entry)) { idx = i; break; }
                    }
                }
            }
            if (idx < 0) return null;
            return (idx / cols.Value + 1, idx % cols.Value + 1, cols.Value);
        }
        catch { return null; }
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
