using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 玩家属性菜单（2026-08-10）：仅披挂页面下短按左摇杆(L3)呼出，上下键逐项播报实时玩家属性，再短按 L3 取消。
/// 独立状态机，不碰 NavMenu 剧情菜单（四套按键规则不受影响）。
///
/// <para><b>2026-10-11 照屏幕全面校准</b>（<c>docs/披挂页玩家属性菜单校准-20261011.md</c>）：
/// 名字、行集、顺序、数值换算全部换成游戏自己在屏幕上用的那一套——
/// 名字 = 词表 <c>GetUIWordDescFText(100 + 属性号)</c>（dump 见 <c>docs/audio/uiword-table-dump.txt</c>）；
/// 行集与顺序 = <c>DSRoleAttrV2.IsShowAttr</c>（10 项，枚举升序）+ <c>IsOnlyShowComplexAttr</c>（四灾耐性 4 项）；
/// 数值 = <c>B1BattleLogicSvc.PostProcessAttr</c>（暴击伤害 +13000、伤害减免封顶 8000）
/// → <c>(int)</c> 截断 → <c>VIAttrV2.UpdateAttrTxt</c>（百分比 ×0.1 后两次截断、非百分比纯整数）。
/// 于是：气力(蓝条)→<b>法力</b>、体力(绿条)→<b>气力</b>、体力回复→<b>气力恢复</b>；
/// 暴击率 300→<b>3%</b>、暴击伤害 0→<b>130%</b>、伤害加成/伤害减免补 %；
/// 删掉屏幕与词表都没有的"棍势"，补上四灾耐性，共 16 项属性；
/// 另按屏幕排版插入两个分区标题行（<b>基础属性</b> 在生命之前、<b>四灾耐性</b> 在四条耐性之前），
/// 所以一共有 18 个可浏览位置（"共N项"念的就是这个数）。
/// 唯一"比屏幕多"的是生命/法力/气力仍念"当前值，最大X"（屏幕只有上限，按用户要求保留）。</para>
///
/// <para><b>2026-11-01 加一行「灵蕴」</b>（用户原话：「在属性列表加一行当前玩家所拥有的灵蕴数量，就放在玩家等级前面吧，
/// 就播报：灵韵：xxxx这样」，目的是不用每次进商店看余额）：位置在「等级」之前，播报格式是「灵蕴：N」——
/// 冒号照用户原话，没跟其它行的「名字，值」对齐；数值走
/// <c>GSG.GamePlayer.BagHelper.GetBagMoneyNum(ResB1.MoneyType.Spirit)</c>，与炼丹页判「灵蕴不足」
/// （<see cref="AlchemyAnnouncer"/> 的 ReadLockHint）是同一条口径，不是另开一套。
/// 于是可浏览位置 18 → <b>19</b>（"共N项"自动跟着变）。</para>
///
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

    /// <summary>值的显示口径（照屏幕，见 <see cref="FormatValue"/>）。</summary>
    enum AttrKind
    {
        /// <summary>非百分比：屏幕念 (int) 截断后的整数。</summary>
        Plain,
        /// <summary>百分比：屏幕 ×0.1 两次截断（正数 == floor(v/100)）后补 %。</summary>
        Percent,
        /// <summary>暴击伤害：屏幕先 +13000（底线 130%）再按百分比显示。</summary>
        CritMultiplier,
        /// <summary>伤害减免：屏幕先封顶 8000（80%）再按百分比显示。</summary>
        DmgDefCapped,
    }

    /// <summary>属性项：菜单名 + 主属性 + 可选的"最大"属性（生命/法力/气力用）+ 显示口径。
    /// UI 文本模式（等级/经验）：等级(EBGUAttrFloat.Pelevel 不随升级变化，探针实锤)和经验都读披挂面板文本
    /// TxtLevel/TxtExpNow/TxtExpTotal——与游戏面板显示绝对一致（2026-08-10 用户 2 级实机确认）。</summary>
    sealed class AttrItem
    {
        public string Name = "";
        public EBGUAttrFloat Key;
        public EBGUAttrFloat? MaxKey;
        public AttrKind Kind = AttrKind.Plain;
        /// <summary>百分比显示时是否把负值夹到 0（屏幕上只有暴击率这么干，VIAttrV2.cs:63-66）。</summary>
        public bool ClampZero;
        /// <summary>分区标题行（2026-10-11 用户要求，照屏幕排版）：只念名字，不念数值、不参与换算。
        /// 对应披挂页展开后那两个小标题（蓝图控件 AttrTitleConA / AttrTitleConB）。</summary>
        public bool Header;
        public string? UINow;    // UI 文本控件名（当前值）
        public string? UITotal;  // UI 文本控件名（总值，可空）
        /// <summary>背包余额行（2026-11-01，目前只有「灵蕴」）：不读战斗属性、也不读页面文本，
        /// 走 <c>GSG.GamePlayer.BagHelper.GetBagMoneyNum(MoneyType.Spirit)</c>，与炼丹/商店同口径。</summary>
        public bool Money;
    }

    /// <summary>菜单项（顺序 = 屏幕顺序：DSRoleAttrV2 的 IsShowAttr 十项按枚举升序，再接四灾耐性 4 项；
    /// 中间插入两个分区标题行，与屏幕展开后的排版一致）。
    /// 名字一律取词表 100+枚举 查出来的原文，不自己译。</summary>
    static readonly AttrItem[] _items =
    {
        // 2026-11-01 用户要求：灵蕴放「等级」前面，播报「灵蕴：xxxx」（冒号照原话）
        new() { Name = "灵蕴", Money = true },
        new() { Name = "等级", UINow = "TxtLevel" },
        new() { Name = "经验", UINow = "TxtExpNow", UITotal = "TxtExpTotal" },
        new() { Name = "基础属性", Header = true },
        new() { Name = "生命", Key = EBGUAttrFloat.Hp, MaxKey = EBGUAttrFloat.HpMax },
        new() { Name = "法力", Key = EBGUAttrFloat.Mp, MaxKey = EBGUAttrFloat.MpMax },
        new() { Name = "气力", Key = EBGUAttrFloat.Stamina, MaxKey = EBGUAttrFloat.StaminaMax },
        new() { Name = "攻击", Key = EBGUAttrFloat.Atk },
        new() { Name = "防御", Key = EBGUAttrFloat.Def },
        new() { Name = "气力恢复", Key = EBGUAttrFloat.StaminaRecover },
        new() { Name = "暴击率", Key = EBGUAttrFloat.CritRate, Kind = AttrKind.Percent, ClampZero = true },
        new() { Name = "暴击伤害", Key = EBGUAttrFloat.CritMultiplier, Kind = AttrKind.CritMultiplier },
        new() { Name = "伤害加成", Key = EBGUAttrFloat.DmgAddition, Kind = AttrKind.Percent },
        new() { Name = "伤害减免", Key = EBGUAttrFloat.DmgDef, Kind = AttrKind.DmgDefCapped },
        new() { Name = "四灾耐性", Header = true },
        new() { Name = "寒冻耐性", Key = EBGUAttrFloat.FreezeDef },
        new() { Name = "火焚耐性", Key = EBGUAttrFloat.BurnDef },
        new() { Name = "毒伤耐性", Key = EBGUAttrFloat.PoisonDef },
        new() { Name = "雷蛰耐性", Key = EBGUAttrFloat.ThunderDef },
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

    /// <summary>拼装当前属性项文本（名字 + 实时数值，读不到提示"无法读取"；分区标题行只念名字）。</summary>
    static string BuildCurrent()
    {
        if (_items.Length == 0) return "";
        var it = _items[_sel];
        if (it.Header) return it.Name;   // 基础属性 / 四灾耐性：屏幕上就是个小标题，不带数值

        // 背包余额行（灵蕴）：名字 + 冒号 + 数字。冒号是用户 2026-11-01 原话的写法，
        // 与其它行的「名字，值」不同，别"顺手统一"改掉。
        if (it.Money)
        {
            long money = ReadMoney();
            return money < 0
                ? it.Name + "：无法读取"
                : it.Name + "：" + money.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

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
        sb.Append(FormatValue(it, v));
        if (it.MaxKey.HasValue)
        {
            // 上限一律按非百分比念（生命/法力/气力的上限就是屏幕上那一个数）
            float m = Read(it.MaxKey.Value);
            if (!float.IsNaN(m)) sb.Append("，最大").Append(Plain(m));
        }
        return sb.ToString();
    }

    /// <summary>播报当前属性项。</summary>
    static void SpeakCurrent()
    {
        if (!IsOpen || _items.Length == 0) return;
        Speak(BuildCurrent());
    }

    /// <summary>照屏幕算显示值（<c>VIAttrV2.UpdateAttrTxt</c> + <c>B1BattleLogicSvc.PostProcessAttr</c>）：
    /// ① PostProcess（暴击伤害 +13000 / 伤害减免封顶 8000）→ ② <c>(int)</c> 截断 → ③ 百分比 / 整数。</summary>
    static string FormatValue(AttrItem it, float v)
    {
        float post = it.Kind switch
        {
            AttrKind.CritMultiplier => v + 13000f,          // B1BattleLogicSvc.cs:950-953（暴伤底线 130%）
            AttrKind.DmgDefCapped => Math.Min(8000f, v),    // 同上 :954-957（减免封顶 80%）
            _ => v,
        };
        int raw = (int)post;                                 // DSRoleAttrV2.cs:206：(int) 截断
        if (it.Kind == AttrKind.Plain) return Plain(raw);

        // VIAttrV2.cs:61：×0.1 两次截断（负数朝零，别简化成 Math.Floor），再补 %
        int pct = (int)((int)(raw * 0.1f) * 0.1f);
        if (it.ClampZero && pct < 0) pct = 0;                // :63-66 只有暴击率夹 0
        return pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>非百分比：屏幕念的就是 (int) 截断后的整数（DSRoleAttrV2.cs:206 → VIAttrV2.cs:79）。
    /// 全限定 CultureInfo：B1UI.GSUI 里也有同名类型（全局 using），裸写会歧义。</summary>
    static string Plain(float v)
        => ((int)v).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>实时读取玩家属性（读不到返回 NaN）。
    /// 注意容器取不到时 <c>BGUFunctionLibraryCS.GetAttrValue</c> 返回 <b>-1f</b>（不是 NaN），
    /// 那种情况按"读不到"处理——宁可说读不到，也不念一个假的 0%／-1。</summary>
    static float Read(EBGUAttrFloat key)
    {
        try
        {
            var p = WkUtils.GetControlledPawn();
            if (p == null || p.IsDestroyed) return float.NaN;
            float v = BGUFunctionLibraryCS.GetAttrValue(p, key);
            return v == -1f ? float.NaN : v;
        }
        catch
        {
            return float.NaN;
        }
    }

    /// <summary>背包灵蕴余额（<c>GetBagMoneyNum(MoneyType.Spirit)</c>，与炼丹页判"灵蕴不足"同一条链路）。
    /// 读不到（无玩家/背包未就绪/异常）返回 <b>-1</b>，调用方按"无法读取"播——宁可说读不到，也不念一个假的 0。</summary>
    static long ReadMoney()
    {
        try
        {
            var bag = GSG.GamePlayer?.BagHelper;
            if (bag == null) return -1;
            return bag.GetBagMoneyNum(ResB1.MoneyType.Spirit);
        }
        catch
        {
            return -1;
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
