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

    /// <summary>挂到 SceneMonitor.OnTick 每周期调用（游戏线程）。</summary>
    public static void Poll()
    {
        try
        {
            // 行囊页没开：复位基线（下次进入重新建基线，不播报）
            if (!GameState.IsPageOpen((int)EnPageID.BagMain))
            {
                _lastTab = -1;
                return;
            }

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
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BagSubTabAnnouncer] 异常: {ex.Message}");
        }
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
