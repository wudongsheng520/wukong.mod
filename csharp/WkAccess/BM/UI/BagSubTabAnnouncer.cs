using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 行囊二级分类播报（2026-08-29）：行囊页内部有 物品/材料/泡制/炼制/任务 5 个分类，
/// 玩家按肩键切换分类时播报当前分类名。
/// 与 BagTabAnnouncer 的区别：那是角色主界面一级页签（行囊/披挂/修行/游记/设置，
/// 轮询 DSRoleMain.WorkingTab）；本类只管"行囊页内部"二级分类，轮询 DSBagMain.WorkingTab。
/// 2026-08-29 用户反馈：进入行囊页时首分类"用品"会打断"行囊"播报——改为首次进入
/// 只建基线不播报，等玩家在分类间切换时才报。
/// </summary>
public static class BagSubTabAnnouncer
{
    public static event Action<string>? OnAnnounce;

    static int _lastTab = -1;   // -1 = 基线未建立（进行囊页只建基线、不播报初始分类）

    // 吞首格子（2026-09 修复"切药品分类被首格避凶药截断"）：播报分类名后置单次标记，
    // 首格子的物品名聚焦播报会 interrupt 截断刚播的分类名 → 吞掉首个物品格子。
    const int EatMaxAgeMs = 600;
    static bool _eatNextFocus;
    static DateTime _eatSetAt;

    /// <summary>挂到 SceneMonitor.OnTick 每周期调用（游戏线程）。2026-09-30：本方法被
    /// XInputPoller 的 33ms 循环（30 次/秒）无条件调用，是全项目唯一高频调用
    /// <c>GSG.UIMgr.GetStackTopUIPage()</c> 的地方（2026-09-30 全库核查：其余 61 处都在 1~2 秒的
    /// SceneMonitor.OnTick 里）。原来背包没开也要先取一次栈顶页才判断"没开"，等于一秒 30 次
    /// 白问游戏引擎；现在把那句引擎调用**短接到"行囊页已打开"这个廉价判断之后**。</summary>
    public static void Poll()
    {
        try
        {
            // 行囊页没开：复位基线（下次进入重新建基线，不播报）
            // 注意：GameState.IsPageOpen 是纯托管查询（锁 + HashSet），不是 UE 互操作——
            // 用它当闸门，背包关闭时一秒 30 次的引擎调用全部省掉，且判断结果不变。
            if (!GameState.IsPageOpen((int)EnPageID.BagMain))
            {
                _lastTab = -1;
                _eatNextFocus = false;   // 离开行囊页作废吞标记
                return;
            }

            // ↓↓ 以下只在"行囊页开着"时执行，逻辑与改动前完全一致 ↓↓
            var page = GSG.UIMgr?.GetStackTopUIPage();
            if (page == null || page.GetType().Name != "UIBagMain") return;

            // DSBagMain.WorkingTab（GSUIBiProp<EBagTab>）→ 当前分类枚举值
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var tabProp = ReflectCache.FieldValue(ds, "WorkingTab");
            var tabRaw = ReflectCache.BiPropValue(tabProp);
            if (tabRaw == null) return;
            // 关键：BiPropValue 返回的是"装箱后的枚举"，不能用 (int)tabRaw 直转，必须 Convert
            int tab = Convert.ToInt32(tabRaw);
            if (tab <= 0) return;   // EBagTab.None

            if (tab == _lastTab) return;
            if (_lastTab == -1) { _lastTab = tab; return; }   // 首次进入只建基线不播报（等玩家切分类再报）
            _lastTab = tab;

            // 名字：读游戏自己显示的 TxtDesc（官方中文，反编译实锤 1889+tab 词条，不硬编码）
            var name = ReadWidgetText(ReflectCache.FieldValue(page, "TxtDesc"));
            if (string.IsNullOrEmpty(name)) name = $"分类{tab}";

            A11yLog.Info($"[BagSubTabAnnouncer] 行囊分类: {name} (tab={tab})");
            OnAnnounce?.Invoke(name);
            _eatNextFocus = true;    // 吞下一个首格子（分类名播报后首格物品名会截断它）
            _eatSetAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagSubTabAnnouncer] 异常: {ex.Message}");
        }
    }

    /// <summary>聚焦入口（UIFocusBuffer 调用）。返回 true = 吞掉本次格子朗读（只吞首格物品名，不负责播报）。</summary>
    public static bool NotifyFocusEnter(string className)
    {
        try
        {
            if (!_eatNextFocus) return false;
            if (!GameState.IsPageOpen((int)EnPageID.BagMain)) { _eatNextFocus = false; return false; }
            if ((DateTime.Now - _eatSetAt).TotalMilliseconds > EatMaxAgeMs) { _eatNextFocus = false; return false; }
            // 只吞行囊物品格子；商店格子（BI_InventoryItem_Shop）复用前缀但非行囊页，排除
            if (!className.StartsWith("BI_InventoryItem", StringComparison.Ordinal)) return false;
            if (className.StartsWith("BI_InventoryItem_Shop", StringComparison.Ordinal)) return false;
            _eatNextFocus = false;   // 单次消费
            return true;
        }
        catch { return false; }
    }

    static string? ReadWidgetText(object? w)
    {
        try
        {
            if (w == null) return null;
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = w.GetType().GetProperty("Text");
            return p?.GetValue(w)?.ToString();
        }
        catch { return null; }
    }
}
