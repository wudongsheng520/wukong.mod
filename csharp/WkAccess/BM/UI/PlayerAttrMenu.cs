using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 玩家属性菜单（2026-08-10）：仅披挂页面下短按左摇杆(L3)呼出，上下键逐项播报实时玩家属性，再短按 L3 取消。
/// 独立状态机，不碰 NavMenu 剧情菜单（四套按键规则不受影响）。
/// 属性项来自探针实测的 EBGUAttrFloat 有效成员（生命/气力/攻击/防御/体力/体力回复/棍势/暴击率/暴击伤害/伤害加成/伤害减免/等级/经验，共 13 项）。
/// 菜单打开期间：UIFocusBuffer 全部静默（上下键翻属性时游戏焦点同步移动，防双重播报）；
/// 离开披挂分类（切页签/关背包）自动关闭。
/// </summary>
public static class PlayerAttrMenu
{
    public static bool IsOpen { get; private set; }

    /// <summary>L3 防抖窗口：防止物理抖动一次按下双触发开/关。</summary>
    const long DebounceMs = 300;

    static long _lastToggleTick = -DebounceMs;
    static int _sel;

    /// <summary>属性项：菜单名 + 主属性 + 可选的"最大"属性（生命/气力/体力用）+ 播报偏移。
    /// UI 文本模式（等级/经验）：等级(EBGUAttrFloat.Pelevel 不随升级变化，探针实锤)和经验都读披挂面板文本
    /// TxtLevel/TxtExpNow/TxtExpTotal——与游戏面板显示绝对一致（2026-08-10 用户 2 级实机确认）。</summary>
    sealed class AttrItem
    {
        public string Name = "";
        public EBGUAttrFloat Key;
        public EBGUAttrFloat? MaxKey;
        public string? UINow;    // UI 文本控件名（当前值）
        public string? UITotal;  // UI 文本控件名（总值，可空）
    }

    static readonly AttrItem[] _items =
    {
        new() { Name = "等级", UINow = "TxtLevel" },
        new() { Name = "经验", UINow = "TxtExpNow", UITotal = "TxtExpTotal" },
        new() { Name = "生命", Key = EBGUAttrFloat.Hp, MaxKey = EBGUAttrFloat.HpMax },
        new() { Name = "气力", Key = EBGUAttrFloat.Mp, MaxKey = EBGUAttrFloat.MpMax },
        new() { Name = "攻击", Key = EBGUAttrFloat.Atk },
        new() { Name = "防御", Key = EBGUAttrFloat.Def },
        new() { Name = "体力", Key = EBGUAttrFloat.Stamina, MaxKey = EBGUAttrFloat.StaminaMax },
        new() { Name = "体力回复", Key = EBGUAttrFloat.StaminaRecover },
        new() { Name = "棍势", Key = EBGUAttrFloat.Pevalue },
        new() { Name = "暴击率", Key = EBGUAttrFloat.CritRate },
        new() { Name = "暴击伤害", Key = EBGUAttrFloat.CritMultiplier },
        new() { Name = "伤害加成", Key = EBGUAttrFloat.DmgAddition },
        new() { Name = "伤害减免", Key = EBGUAttrFloat.DmgDef },
    };

    /// <summary>此刻在不在"披挂"这个上下文里（一级分类=披挂 <b>且</b> 披挂页在台上）。
    /// 开关守卫与"离开披挂页自动关闭"共用这一句，口径只有一份。
    ///
    /// <para><b>2026-10-05 实机修复</b>（用户报"键盘 L 在披挂页呼不出菜单"＋"切到根器页菜单不关"）：
    /// ① 分类账 <see cref="BagTabAnnouncer.CurrentTabType"/> 只有 <c>XInputPoller</c> 在轮询；
    /// ② 页面账原来只看 <c>GameState.IsPageOpen(EquipMain)</c>，而**关页/换页那一拍账本可能还没更新**。
    /// 现在 ① 的轮询改成与手柄无关（没接手柄也跑，见 XInputPoller），② 换成
    /// <see cref="GameState.IsEquipPageShowing"/>（账本 + 直接问游戏一次）。</para></summary>
    public static bool IsEquipContext()
        => BagTabAnnouncer.CurrentTabType == ERoleUIType.Equip && GameState.IsEquipPageShowing;

    /// <summary>短按 L3（XInputPoller 调用，游戏线程）：仅披挂分类下开/关菜单，其余情况静默。</summary>
    public static void Toggle()
    {
        try
        {
            long now = Environment.TickCount;
            if (now - _lastToggleTick < DebounceMs) return;
            _lastToggleTick = now;

            // 仅披挂分类生效（页面实例复用，不能用页面可见性判断，必须看分类）
            // 2026-08-12 修复：加 EquipMain 页面可见性双判定——关背包后 CurrentTabType 可能残留 Equip
            // （清空依赖轮询，战斗主界面无聚焦事件不触发），战斗主界面按 L3 会误开菜单播"无法读取"
            // 2026-08-29 方案 B：字符串"披挂"改枚举 ERoleUIType.Equip（语言无关）
            // 2026-10-05：两句并成 IsEquipContext()，并把拒绝原因记成 Info——原先记 Debug，
            //   文件日志只收 Info 以上，实机上"按了没反应"在日志里一点痕迹都没有，白排查一轮。
            if (!IsEquipContext())
            {
                A11yLog.Info($"[PlayerAttrMenu] 守卫: 不在披挂页，忽略（分类={BagTabAnnouncer.CurrentTabType}，"
                             + $"披挂页在台上={GameState.IsEquipPageShowing}）");
                return;
            }

            if (IsOpen)
            {
                IsOpen = false;
                Speak("已关闭");
                return;
            }

            IsOpen = true;
            _sel = 0;
            A11yLog.Info($"[PlayerAttrMenu] 玩家属性菜单打开（共{_items.Length}项）");
            // 合并成一句播报：两次 interrupt 连续调用第二次会掐掉第一次（实测"共X项"被吞）
            Speak($"玩家属性，共{_items.Length}项，{BuildCurrent()}");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[PlayerAttrMenu] Toggle 异常: {ex.Message}");
        }
    }

    /// <summary>菜单上键（XInputPoller 调用）：上一项。</summary>
    public static void OnUp()
    {
        if (!IsOpen || _items.Length == 0) return;
        _sel = (_sel - 1 + _items.Length) % _items.Length;
        SpeakCurrent();
    }

    /// <summary>菜单下键（XInputPoller 调用）：下一项。</summary>
    public static void OnDown()
    {
        if (!IsOpen || _items.Length == 0) return;
        _sel = (_sel + 1) % _items.Length;
        SpeakCurrent();
    }

    /// <summary>离开披挂分类/关背包时自动关闭（XInputPoller 轮询调用）。
    /// 2026-10-05：日志提到 Info——"菜单自己关了没"是排查这类"菜单卡住"的第一现场。</summary>
    public static void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        A11yLog.Info($"[PlayerAttrMenu] 离开披挂页，菜单自动关闭（分类={BagTabAnnouncer.CurrentTabType}，"
                     + $"披挂页在台上={GameState.IsEquipPageShowing}）");
    }

    /// <summary>拼装当前属性项文本（名字 + 实时数值，读不到提示"无法读取"）。</summary>
    static string BuildCurrent()
    {
        if (_items.Length == 0) return "";
        var it = _items[_sel];
        var sb = new System.Text.StringBuilder();
        sb.Append(it.Name).Append('，');

        // UI 文本模式（经验）：读披挂页 TxtExpNow/TxtExpTotal
        if (it.UINow != null)
        {
            var now = ReadPageText(it.UINow);
            if (now == null)
            {
                sb.Append("无法读取");
                return sb.ToString();
            }
            sb.Append(now);
            if (it.UITotal != null)
            {
                var total = ReadPageText(it.UITotal);
                if (total != null) sb.Append("，总").Append(total);
            }
            return sb.ToString();
        }

        float v = Read(it.Key);
        if (float.IsNaN(v))
        {
            sb.Append("无法读取");
            return sb.ToString();
        }
        sb.Append(FormatNum(v));
        if (it.MaxKey.HasValue)
        {
            float m = Read(it.MaxKey.Value);
            if (!float.IsNaN(m)) sb.Append("，最大").Append(FormatNum(m));
        }
        return sb.ToString();
    }

    /// <summary>播报当前属性项。</summary>
    static void SpeakCurrent()
    {
        if (!IsOpen || _items.Length == 0) return;
        Speak(BuildCurrent());
    }

    /// <summary>整数原样、小数保留一位。</summary>
    static string FormatNum(float v)
    {
        return v == (float)Math.Floor(v) ? ((int)v).ToString() : v.ToString("0.#");
    }

    /// <summary>实时读取玩家属性（读不到返回 NaN）。</summary>
    static float Read(EBGUAttrFloat key)
    {
        try
        {
            var p = WkUtils.GetControlledPawn();
            if (p == null || p.IsDestroyed) return float.NaN;
            return BGUFunctionLibraryCS.GetAttrValue(p, key);
        }
        catch
        {
            return float.NaN;
        }
    }

    /// <summary>按名读顶层页面文本控件（经验等 UI 显示数据；读不到返回 null）。</summary>
    static string? ReadPageText(string childName)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            var root = topPage.GetRootBUIWidget();
            if (root == null || !root.IsValidLowLevel()) return null;
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            if (w is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "Text Block") return s.Trim();
            }
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            var t = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t.Trim();
            var p = w.GetType().GetProperty("Text");
            t = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t.Trim();
        }
        catch { }
        return null;
    }

    static void Speak(string text)
    {
        try
        {
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[PlayerAttrMenu] 播报异常: {ex.Message}");
        }
    }
}
