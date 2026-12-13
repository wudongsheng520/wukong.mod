using UnrealEngine.InputCore;
using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// <b>键位表：mod 全部键盘功能键的唯一真相源</b>（2026-10-11 新建，"搬家"的成品；计划见
/// <c>docs/键位自定义-实施计划.md</c> §五 第 1 步、现状全表见 <c>docs/键位配置表-20261011.md</c>）。
///
/// <para><b>为什么要有这张表</b>：搬家之前"mod 占了哪些键"散在五个地方——键盘主通道
/// （<c>KeyBindings</c> 里三十来行 <c>KeyboardPoller.Bind</c>）、<c>J</c>/<c>K</c> 那一路
/// （<c>MouseHoldKeys</c> 自己订一次按键事件、自己认键）、方向键转镜头那一路（<c>CameraTurnKeys</c>
/// 自己读 VK）、手柄那两路。而"玩家自己改键"的本质就是"表里某一行的键被换掉"——
/// 表不立起来，同一份判断要抄五遍。现在：<b>一行 = 一个功能</b>，带稳定 ID（<c>kb.*</c>）、
/// 出厂默认键、修饰键要求、中文名、动作、以及"按住型"的松开回调；运行时改键只动
/// <see cref="Entry.Key"/> 一处。</para>
///
/// <para><b>这条路现在怎么跑</b>：<see cref="KeyboardPoller"/> 订游戏的
/// <c>Evt_OnKeyDownEvent</c>/<c>Evt_OnKeyUpEvent</c>，按下那一下问一次
/// <see cref="Match"/>（键 + 修饰键状态 → 该响哪一条），匹配上就把 <see cref="Entry.Fn"/> 排队到游戏线程；
/// 松开那一下再问一次 <see cref="MatchUp"/>（"按住型"要补松开）。<b>收键口收的是游戏键 <c>FKey</c></b>，
/// 不再是"Win32 键码 → 死名单"那一层——那层是改键的第一个坑（名单外的键静默丢弃，
/// 玩家一改键就是"按了没反应"），这次一并铲掉。</para>
///
/// <para><b>谁在表里、谁不给改</b>（计划 §六）：与游戏撞车的那批（方向键、退格、
/// ESC、<c>E</c>）与开发键（<c>Ctrl+E</c>/<c>Ctrl+Z</c> 四路）照旧登记在表里、功能一个字不改，
/// 但 <see cref="Entry.PlayerEditable"/> 为假 → 不进「键位设置」界面。
/// <b>2026-12-13</b>：<c>回车</c> 那三条（锁定目标/传送/解锁全部）改成可改（用户拍板），
/// 门内的"回车 = 确认"则拆成写死的固定键（<c>KeyBindings.TryFixedMenuEnter</c>，不进本表）。
/// 手柄那两路（<c>XInputPoller</c> 与加载器的 <c>Y</c>）不在本表：键位归游戏，本轮不开放。</para>
///
/// <para><b>与"恢复默认"的关系</b>：<c>Default*</c> 是出厂值，玩家改键只写非 <c>Default</c> 那几个字段；
/// <see cref="RestoreDefaults"/> 把后者贴回前者。</para>
/// </summary>
internal static class KeyTable
{
    /// <summary>一条键位对某个修饰键的要求（与搬家前 <c>KeyboardPoller.KeyMod</c> 逐字同义）。</summary>
    internal enum Req
    {
        /// <summary>不关心：按着也认、没按也认。裸键的出厂默认——这是 2026-10-06 那次修复的核心
        /// （按着 Shift 疾跑时按 <c>G</c>/<c>H</c>/<c>F3</c> 照样认）。
        /// <para><b>⚠ 同一个物理键上还挂着带修饰键的条目时，裸键那一条不能留 <see cref="Any"/></b>：
        /// 全 <see cref="Any"/> 对任何修饰键状态都算"匹配"，而 <see cref="Match"/> 取的是第一条匹配的
        /// → 它排在前面就把后面那几条组合键整条盖住（2026-10-11 修的那个回归：
        /// 回车 / <c>\</c> / O / U / I 的裸键一律写 <see cref="No"/>，E 排 Ctrl、Tab 排 Alt；
        /// <see cref="SelfCheck"/> 里那道"遮蔽检查"会报警）。</para></summary>
        Any = -1,
        /// <summary>必须没按着。</summary>
        No = 0,
        /// <summary>必须按着。</summary>
        Yes = 1,
    }

    /// <summary>表里一行。字段含义见类注释。</summary>
    internal sealed class Entry
    {
        /// <summary>稳定 ID（配置里就用它当键名，如 <c>key.kb.scan.interact</c>）。改它 = 老配置失效，别乱改。</summary>
        public string Id = "";
        /// <summary>玩家看得懂的中文名（"扫描交互物"），菜单与播报都用它。</summary>
        public string Name = "";
        /// <summary>出厂默认：键 + 修饰键要求（"恢复默认"贴回来的就是这一组）。</summary>
        public FKey DefaultKey;
        public Req DefaultShift = Req.Any, DefaultCtrl = Req.Any, DefaultAlt = Req.Any;
        /// <summary>此刻生效的键 + 修饰键要求（玩家改键改的是这几个）。</summary>
        public FKey Key;
        public Req Shift = Req.Any, Ctrl = Req.Any, Alt = Req.Any;
        /// <summary>按下时干什么。</summary>
        public Action Fn = delegate { };
        /// <summary>松开时干什么（只有"按住型"的 <c>J</c>/<c>K</c> 有；其余为 null = 松手不管）。</summary>
        public Action? FnUp;
        /// <summary>是不是"按住型"（轻/重击按住即蓄力）——条目播报与改键台词要用。</summary>
        public bool IsHold;
        /// <summary>给不给玩家在「键位设置」里改（与游戏撞车的键 + 开发键为假）。</summary>
        public bool PlayerEditable = true;

        public void RestoreDefault()
        {
            Key = DefaultKey;
            Shift = DefaultShift; Ctrl = DefaultCtrl; Alt = DefaultAlt;
        }
    }

    static readonly List<Entry> _entries = new();
    static readonly Dictionary<string, Entry> _byId = new();
    /// <summary>物理键 → 该键上的条目（修饰键不同就是不同行）；派发是 O(该键上的行数)，不是 O(全表)。</summary>
    static readonly Dictionary<FKey, List<Entry>> _byKey = new();

    /// <summary>表里所有条目（登记顺序 = 同键多行时的优先顺序，见 <see cref="Match"/>）。</summary>
    public static IReadOnlyList<Entry> Entries => _entries;

    /// <summary>装配整张表（<c>ModMain</c> 里调一次）。**每次都先清空再重建**——与
    /// <c>SettingsRegistry.Build</c> 同一个理由：热重载后条目不会翻倍、不会"建过就不再建"。
    /// 收尾做一次自检：<b>同一个"键 + 修饰键"不许被两条都标明"玩家可改"的条目占着</b>
    /// （那种情况在改键界面里玩家自己就会踩到，而且分不清归谁）——只在启动日志里报。</summary>
    public static void Init()
    {
        _entries.Clear();
        _byId.Clear();
        _byKey.Clear();
        KeyBindings.RegisterAll();
        RebuildIndex();
        SelfCheck();
        A11yLog.Info($"[键位表] ✅ 装配完成：{_entries.Count} 条键位（其中玩家可改 "
                     + $"{_entries.Count(x => x.PlayerEditable)} 条）");
    }

    /// <summary>装配自检（见 <see cref="Init"/>）。两道：
    /// <list type="number">
    /// <item>同一个"键 + 修饰键"不许被两条都标明"玩家可改"的条目占着（玩家自己改键时会踩到）；</item>
    /// <item><b>遮蔽检查</b>（2026-10-11 补这道：上一个版本就是栽在这里，玩家反馈"所有 Alt/Shift 组合键
    /// 都用不了了"）—— 同一个物理键上，若排在<b>前面</b>的那条 a "管得更宽"（b 能命中的每一种修饰键
    /// 状态 a 也能命中），那 b <b>永远按不出来</b>。两种典型：
    /// ① a 全 <see cref="Req.Any"/>（裸键不挑），b 要求按着某几个修饰键
    /// —— 26.10.10/26.10.10.2 的 <c>Shift+回车</c>/<c>Alt+\</c>/<c>Shift+O</c> 就是这么没的；
    /// ② a、b 都要求同一个修饰键，但 a 没把"另一个"排掉
    /// —— <c>Ctrl+E</c> 吃掉 <c>Ctrl+Shift+E</c>（同一批，只在调试版存在）。
    /// 点名 + 给出该补什么，免得又靠人肉看代码。</item>
    /// </list>
    /// 两道都只在启动日志里报（不拦、不崩）。</summary>
    static void SelfCheck()
    {
        try
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                var a = _entries[i];
                if (!a.PlayerEditable) continue;
                for (int j = i + 1; j < _entries.Count; j++)
                {
                    var b = _entries[j];
                    if (!b.PlayerEditable) continue;
                    if (a.Key.Equals(b.Key) && a.Shift == b.Shift && a.Ctrl == b.Ctrl && a.Alt == b.Alt)
                        A11yLog.Warning($"[键位表] ⚠ 装配冲突：{a.Name} 与 {b.Name} 占了同一个键位组合"
                                        + $"（{Describe(a)}）——先登记的那条生效，另一条按不出来");
                }
            }

            // ② 遮蔽检查：前面那条"管得更宽" → 后面那条一辈子轮不到
            for (int i = 0; i < _entries.Count; i++)
            {
                var a = _entries[i];
                for (int j = i + 1; j < _entries.Count; j++)
                {
                    var b = _entries[j];
                    if (!a.Key.Equals(b.Key)) continue;
                    if (a.Shift == b.Shift && a.Ctrl == b.Ctrl && a.Alt == b.Alt) continue;   // ① 已经报过
                    if (!Covers(a.Shift, b.Shift) || !Covers(a.Ctrl, b.Ctrl) || !Covers(a.Alt, b.Alt)) continue;
                    A11yLog.Warning($"[键位表] ⚠ 遮蔽：{a.Name}（{Describe(a)}）排在 {b.Name}（{Describe(b)}）"
                                    + "前面，把后者整个盖住了 —— 后者永远按不出来。"
                                    + "修法：让前面那一条把它不挑、而后面那条要求按着的修饰键写成 Req.No"
                                    + $"（本例就是给 {a.Name} 补 {Missing(a, b)}）");
                }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[键位表] 自检异常: {ex.Message}"); }
    }

    /// <summary>a 的要求是不是"包含了"b 的：a 是 <see cref="Req.Any"/>（按着没按着都认）
    /// 或者与 b 要的一模一样 → b 能命中的每一种状态 a 也能命中（遮蔽判据）。</summary>
    static bool Covers(Req a, Req b) => a == Req.Any || a == b;

    /// <summary>遮蔽时该给前面那条补什么（诊断文本用）：把它不挑、而后面那条要求按着的那些修饰键列出来。</summary>
    static string Missing(Entry a, Entry b)
    {
        var s = new List<string>();
        if (a.Shift == Req.Any && b.Shift == Req.Yes) s.Add("shift: Req.No");
        if (a.Ctrl == Req.Any && b.Ctrl == Req.Yes) s.Add("ctrl: Req.No");
        if (a.Alt == Req.Any && b.Alt == Req.Yes) s.Add("alt: Req.No");
        return s.Count > 0 ? string.Join("、", s) : "（这两个要求和别的行冲突了，得重排顺序）";
    }

    /// <summary>登记一行。**只在启动装配时调用**（<c>KeyBindings.RegisterAll</c>）。
    /// 修饰键要求默认全 <see cref="Req.Any"/>（裸键不挑修饰键）。
    /// <para><b>⚠ 写一个 <see cref="Req.Yes"/> 并不暗含"另一个修饰键是 No"</b>：要排掉谁，
    /// 就必须自己写 <see cref="Req.No"/>。漏写的后果是那条更宽的条目盖住同键上更严的条目
    /// （2026-10-11 修的两批都是这么来的：裸键盖住组合键、<c>Ctrl+E</c> 盖住 <c>Ctrl+Shift+E</c>），
    /// 见 <see cref="SelfCheck"/> 的遮蔽检查。</para></summary>
    public static Entry Add(string id, string name, FKey key, Action fn,
                           Req shift = Req.Any, Req ctrl = Req.Any, Req alt = Req.Any,
                           bool playerEditable = true, Action? fnUp = null, bool isHold = false)
    {
        var e = new Entry
        {
            Id = id, Name = name,
            DefaultKey = key, DefaultShift = shift, DefaultCtrl = ctrl, DefaultAlt = alt,
            Key = key, Shift = shift, Ctrl = ctrl, Alt = alt,
            Fn = fn, FnUp = fnUp, IsHold = isHold, PlayerEditable = playerEditable,
        };
        _entries.Add(e);
        _byId[id] = e;
        return e;
    }

    /// <summary>全部登记完之后的收尾：按"此刻生效的键"建派发索引。</summary>
    public static void RebuildIndex()
    {
        _byKey.Clear();
        foreach (var e in _entries)
        {
            if (!_byKey.TryGetValue(e.Key, out var list)) { list = new List<Entry>(); _byKey[e.Key] = list; }
            list.Add(e);
        }
    }

    /// <summary>玩家的改键值贴回表里之后再自检一次（<see cref="KeyConfig.Apply"/> 收尾调用）。
    /// 出厂表装配时 <see cref="Init"/> 已经查过一遍，但<b>玩家自己改的键也可能造出遮蔽</b>
    /// （例：把「声呐信标开关」绑成裸 <c>\</c> → 它跟「报锁定目标方位」同一个键、又排在后面，
    /// 就永远按不出来）。只报日志，不拦、不改玩家配置。</summary>
    public static void VerifyAfterConfig() => SelfCheck();

    public static Entry? Get(string id) => _byId.TryGetValue(id, out var e) ? e : null;

    /// <summary>这个物理键在表里有没有条目（诊断日志用：区分"没绑过"与"绑过但修饰键没配上"）。</summary>
    public static bool IsBound(FKey key) => _byKey.ContainsKey(key);

    static List<Entry>? OnKey(FKey key) => _byKey.TryGetValue(key, out var l) ? l : null;

    /// <summary>派发判据（与搬家之前 <c>KeyboardPoller.Dispatch</c> 的语义逐字一致，只是数据换了出处）：
    /// <list type="number">
    /// <item>键 + 修饰键状态<b>完全对上</b>的那一条（判据 <see cref="Ok"/>，定义在
    /// <c>KeyboardPoller.KeyMod</c> 时代就写死的那三条：<see cref="Req.Any"/> 不看修饰键、
    /// <c>No</c> 要求没按着、<c>Yes</c> 要求按着）；</item>
    /// <item>没有完全对上的 → 取第一条"什么修饰键都不要求（全 <see cref="Req.Any"/>）"的
    /// ——裸键默认不挑修饰键，这就是 2026-10-06 要修的那件事；</item>
    /// <item>再没有 → null（调用方留一行日志，不静默——"按了没反应"要查得出来）。</item>
    /// </list>
    /// <para><b>⚠ 顺序是有语义的，"先登记先赢"只在同一物理键内部生效</b>：一条全 <see cref="Req.Any"/>
    /// 的条目<b>在任何修饰键状态下都算"完全对上"</b>，所以它排在前面时，后面那些
    /// <see cref="Req.Yes"/> 的条目一辈子轮不到（这就是 26.10.10 / 26.10.10.2 里
    /// "所有 Shift/Alt 组合键失效"的根因：裸键写了 Any）。正确的写法是<b>裸键明写
    /// <see cref="Req.No"/></b>（<c>KeyBindings</c> 里 O/U/I/<c>\</c>/回车/E/Tab 就是这么写的），
    /// 顺序再按显示顺序排；那个"取第一条匹配"的循环本身<b>不做</b>"带修饰键的优先"这种聪明事
    /// ——判断权在表里，不在判据里。<see cref="SelfCheck"/> 的遮蔽检查会替这条兜底。</para></summary>
    public static Entry? Match(FKey key, bool shift, bool ctrl, bool alt)
    {
        var list = OnKey(key);
        if (list == null) return null;
        Entry? anyFallback = null, noFallback = null;
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            if (Ok(e.Shift, shift) && Ok(e.Ctrl, ctrl) && Ok(e.Alt, alt)) return e;
            if (anyFallback == null && e.Shift == Req.Any && e.Ctrl == Req.Any && e.Alt == Req.Any
                && !shift && !ctrl && !alt) anyFallback = e;
            if (noFallback == null && e.Shift == Req.Any && e.Ctrl == Req.Any && e.Alt == Req.Any)
                noFallback = e;
        }
        return anyFallback ?? noFallback;
    }

    /// <summary>单条要求是否满足（搬家前 <c>KeyboardPoller.Ok</c> 原样）。</summary>
    static bool Ok(Req want, bool held) => want == Req.Any || (want == Req.Yes) == held;

    /// <summary>松开判据：只服务"按住型"（<c>J</c>/<c>K</c> 的补松开与按下沿复位）——
    /// 键是玩家按的那个物理键，修饰键状态在这条路上没有意义，所以取该键上第一条有松开回调的。</summary>
    public static Entry? MatchUp(FKey key)
    {
        var list = OnKey(key);
        if (list == null) return null;
        for (int i = 0; i < list.Count; i++) if (list[i].FnUp != null) return list[i];
        return null;
    }

    // ── 改键（第 2 步接配置、第 3 步接界面，两处都走这里）─────────────────────

    /// <summary>把某一行的键换掉（改键的唯一入口：字段、索引、配置一次改齐）。
    /// 调用方负责播报与重复提醒（见 <c>KeyCapture</c>）。改键界面只做"一个修饰键 + 一个主键"，
    /// 所以进来的三个要求要么 <see cref="Req.Yes"/> 要么 <see cref="Req.No"/>。</summary>
    public static void SetKey(string id, FKey key, Req shift, Req ctrl, Req alt)
    {
        var e = Get(id);
        if (e == null)
        {
            A11yLog.Warning($"[键位表] 改键失败：没有这个条目 {id}");
            return;
        }
        e.Key = key; e.Shift = shift; e.Ctrl = ctrl; e.Alt = alt;
        RebuildIndex();
        KeyConfig.Save(e);
        A11yLog.Info($"[键位表] {e.Name} → {Describe(e)}");
    }

    /// <summary>恢复全部出厂键（界面里那条「键位恢复默认」）。</summary>
    public static void RestoreDefaults()
    {
        foreach (var e in _entries) e.RestoreDefault();
        RebuildIndex();
        KeyConfig.ClearAll();
        A11yLog.Info($"[键位表] 已恢复默认键位（{_entries.Count} 条）");
    }

    /// <summary><b>改键时的撞键判据</b>：同一颗键上，两行的修饰键要求<b>有任何交集</b>就算撞
    /// （玩家按一下会同时命中两条 → 另一条永远按不出来）。
    ///
    /// <para>为什么不能只判"一模一样"：<see cref="Req.Any"/> 那一行对任何修饰键状态都算匹配，而
    /// <see cref="Match"/> 取先登记的那条 —— 玩家把新功能绑到 <c>Ctrl+回车</c>，表面上没跟裸回车
    /// "重复"，实际上按不出来（<see cref="SelfCheck"/> 的遮蔽检查说的就是这种）。所以这里按
    /// "有没有一个修饰键状态能同时满足两边"来判：<see cref="Req.Any"/> 与谁都相交，
    /// <see cref="Req.Yes"/> 只与 <see cref="Req.Yes"/>/<see cref="Req.Any"/> 相交，
    /// <see cref="Req.No"/> 只与 <see cref="Req.No"/>/<see cref="Req.Any"/> 相交。</para></summary>
    public static Entry? FirstOverlap(string exceptId, FKey key, Req shift, Req ctrl, Req alt)
    {
        foreach (var e in _entries)
        {
            if (e.Id == exceptId) continue;
            if (!e.Key.Equals(key)) continue;
            if (Overlaps(e.Shift, shift) && Overlaps(e.Ctrl, ctrl) && Overlaps(e.Alt, alt)) return e;
        }
        return null;
    }

    /// <summary>两个修饰键要求有没有交集（<see cref="FirstOverlap"/> 用）。</summary>
    static bool Overlaps(Req a, Req b) => a == Req.Any || b == Req.Any || a == b;

    // ── 播报用文本 ─────────────────────────────────────────────

    /// <summary>某一行此刻的键位文本（"O键" / "Shift+O键"），菜单条目的值就是它。</summary>
    public static string Describe(Entry e) => Describe(e.Key, e.Shift, e.Ctrl, e.Alt);

    /// <summary>按 ID 取那一行现在是什么键（"回车键" / "Shift+F键"），条目不存在就给"该键"。
    /// <para>2026-12-13 起「锁定目标 / 传送 / 解锁全部」三条可由玩家改键，所以台词与日志里
    /// <b>不能再写死"回车"</b>（否则玩家改到 F 之后，日志和拒绝对话还在说回车）。</para></summary>
    public static string KeyTextOf(string id)
    {
        var e = Get(id);
        return e == null ? "该键" : Describe(e);
    }

    /// <summary>"键 + 修饰键" → 中文文本。修饰键顺序固定 Shift→Ctrl→Alt（与历史日志的写法一致）。</summary>
    public static string Describe(FKey key, Req shift, Req ctrl, Req alt)
    {
        var s = "";
        if (shift == Req.Yes) s += "Shift+";
        if (ctrl == Req.Yes) s += "Ctrl+";
        if (alt == Req.Yes) s += "Alt+";
        return s + KeyText(key);
    }

    /// <summary>游戏键 → 中文键名（"O键" / "回车键" / "PageUp键"）。
    /// <para>名字出处是 <see cref="KeyNames"/> 反查：<c>EKeys</c> 那边"从键取名字"的口子在本仓库的
    /// USharp 封装里不可用（2026-10-11 编译实锤：<c>FKey</c> 没有 <c>KeyName</c> 成员），
    /// 表外的键退回 <c>EKeys.Xxx</c> 这种 <c>ToString()</c> 剥前缀的形态。</para></summary>
    public static string KeyText(FKey key)
    {
        var name = KeyName(key);
        if (name.Length == 1 && char.IsLetter(name[0])) return name + "键";
        if (name.Length == 2 && name[0] == 'F' && char.IsDigit(name[1])) return name + "键";
        return name switch
        {
            "Backslash" => "反斜杠键",
            "RightBracket" => "右中括号键",   // 2026-10-24「报节点方位」的出厂键（在反斜杠左边）
            "Semicolon" => "分号键",   // 2026-10-23「视角回中」的出厂键（播报成"分号键"而不是"Semicolon键"）
            "BackSpace" => "退格键",
            "Enter" => "回车键",
            "Escape" => "Esc键",
            "SpaceBar" => "空格键",
            "Tab" => "Tab键",
            "PageUp" => "PageUp键",
            "PageDown" => "PageDown键",
            "Up" => "方向上键",
            "Down" => "方向下键",
            "Left" => "方向左键",
            "Right" => "方向右键",
            "LeftShift" => "左Shift键",
            "RightShift" => "右Shift键",
            "LeftControl" => "左Ctrl键",
            "RightControl" => "右Ctrl键",
            "LeftAlt" => "左Alt键",
            "RightAlt" => "右Alt键",
            _ => name + "键",
        };
    }

    /// <summary>键 → 键名（配置里存的、播报里用的都是它）。</summary>
    public static string KeyName(FKey key)
    {
        if (_reverse.TryGetValue(key, out var n)) return n;
        var s = key.ToString() ?? "";
        int dot = s.LastIndexOf('.');
        return dot >= 0 && dot + 1 < s.Length ? s.Substring(dot + 1) : s;
    }

    /// <summary>键名（<c>EKeys</c> 的字段名，如 "O" / "PageUp"）→ 游戏键；认不出返回 null。
    /// 配置里存的就是键名（人手工改配置文件时可读）。</summary>
    public static FKey? KeyFromName(string name) => KeyNames.TryGetValue(name, out var k) ? k : null;

    static readonly Dictionary<FKey, string> _reverse = new();

    static KeyTable()
    {
        foreach (var kv in KeyNames) if (!_reverse.ContainsKey(kv.Value)) _reverse[kv.Value] = kv.Key;
    }

    /// <summary>键名 → 游戏键（"收到什么键就认什么键"这份名单）。收键口改成收 <c>FKey</c> 之后，
    /// 这张表只服务两件事：① 默认键表写起来可读；② 配置文件里的键名要能贴回来。
    /// <b>不在这里 = 玩家绑不了</b>（改键时按到表外的键会提示"这个键暂不支持"）。</summary>
    public static readonly Dictionary<string, FKey> KeyNames = new()
    {
        // 字母
        { "A", EKeys.A }, { "B", EKeys.B }, { "C", EKeys.C }, { "D", EKeys.D }, { "E", EKeys.E },
        { "F", EKeys.F }, { "G", EKeys.G }, { "H", EKeys.H }, { "I", EKeys.I }, { "J", EKeys.J },
        { "K", EKeys.K }, { "L", EKeys.L }, { "M", EKeys.M }, { "N", EKeys.N }, { "O", EKeys.O },
        { "P", EKeys.P }, { "Q", EKeys.Q }, { "R", EKeys.R }, { "S", EKeys.S }, { "T", EKeys.T },
        { "U", EKeys.U }, { "V", EKeys.V }, { "W", EKeys.W }, { "X", EKeys.X }, { "Y", EKeys.Y },
        { "Z", EKeys.Z },
        // 数字（主键盘那一排）
        { "Zero", EKeys.Zero }, { "One", EKeys.One }, { "Two", EKeys.Two }, { "Three", EKeys.Three },
        { "Four", EKeys.Four }, { "Five", EKeys.Five }, { "Six", EKeys.Six }, { "Seven", EKeys.Seven },
        { "Eight", EKeys.Eight }, { "Nine", EKeys.Nine },
        // 功能键
        { "F1", EKeys.F1 }, { "F2", EKeys.F2 }, { "F3", EKeys.F3 }, { "F4", EKeys.F4 },
        { "F5", EKeys.F5 }, { "F6", EKeys.F6 }, { "F7", EKeys.F7 }, { "F8", EKeys.F8 },
        { "F9", EKeys.F9 }, { "F10", EKeys.F10 }, { "F11", EKeys.F11 }, { "F12", EKeys.F12 },
        // 常用编辑/导航键
        { "Enter", EKeys.Enter }, { "Escape", EKeys.Escape }, { "Tab", EKeys.Tab },
        { "BackSpace", EKeys.BackSpace }, { "SpaceBar", EKeys.SpaceBar },
        { "Up", EKeys.Up }, { "Down", EKeys.Down }, { "Left", EKeys.Left }, { "Right", EKeys.Right },
        { "PageUp", EKeys.PageUp }, { "PageDown", EKeys.PageDown },
        { "Home", EKeys.Home }, { "End", EKeys.End },
        { "Insert", EKeys.Insert }, { "Delete", EKeys.Delete },
        // 标点（反斜杠那三个键位要用）
        { "Backslash", EKeys.Backslash },
        { "Comma", EKeys.Comma }, { "Period", EKeys.Period }, { "Slash", EKeys.Slash },
        { "Semicolon", EKeys.Semicolon }, { "Apostrophe", EKeys.Apostrophe },
        { "LeftBracket", EKeys.LeftBracket }, { "RightBracket", EKeys.RightBracket },
        { "Equals", EKeys.Equals },
        // 小键盘
        { "NumPadZero", EKeys.NumPadZero }, { "NumPadOne", EKeys.NumPadOne },
        { "NumPadTwo", EKeys.NumPadTwo }, { "NumPadThree", EKeys.NumPadThree },
        { "NumPadFour", EKeys.NumPadFour }, { "NumPadFive", EKeys.NumPadFive },
        { "NumPadSix", EKeys.NumPadSix }, { "NumPadSeven", EKeys.NumPadSeven },
        { "NumPadEight", EKeys.NumPadEight }, { "NumPadNine", EKeys.NumPadNine },
    };
}
