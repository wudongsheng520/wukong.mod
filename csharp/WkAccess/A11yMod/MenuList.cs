namespace WkAccess.A11yMod;

/// <summary>
/// 设置菜单第 2 层"明细列表"的一项（2026-09-25 从剧情站点那套抽出来通用化）：
/// 一行文本 + 若干可选动作（第 3 层）。文本用 <c>Func</c> 而不是字符串，因为要看实时距离
/// （剧情站点的"方位/距离"必须每翻一项重算，不能进列表时冻结）。
/// </summary>
public sealed class MenuListItem
{
    public Func<string> Text = () => "";
    public List<MenuAction> Actions = new();

    /// <summary>「再往里钻一层」的条目行提供者（2026-11-08 加，片尾演职表第一个用）：
    /// 非空 = 回车进入第 4 层，↑↓ 一行一行念这里给的文本（退格回本列表）。
    /// 与 <see cref="Actions"/> 的区别：动作层（第 3 层）是"导航/传送"这种执行完要关菜单的事，
    /// 这里是"纯念给你听"的浏览层，菜单不关、层级不丢。</summary>
    public Func<List<string>>? Drill;

    /// <summary>这一条"只能念一句、带不了路"时填（2026-11-06 用户口径：念完提示**不许退出菜单**，
    /// 只有选了「导航」「传送」才退出）。
    /// <para>回车直接念它，**菜单不关、层级不变**（还在列表里，↑↓ 接着翻）。
    /// 有 <see cref="Actions"/> 的条目忽略这个字段——真去带路/传送的照旧执行并关菜单。</para>
    /// <para>为什么需要它：<see cref="SettingsMenu.RunCurrentAction"/> 执行任何动作前都会先
    /// <c>HandOff()</c>（静默关门、解锁静音闸，那是给"回游戏里播报导航"设计的）。把"只念一句话"
    /// 做成动作，代价不是"多按一次回车"，而是**听完一句就被踢出菜单**，想听下一条得重新开门、
    /// 数着组名翻回来。所以"念话"不是动作。</para>
    /// <para><b>规矩</b>：动作层只许出现「导航」「传送」两种；别的都走这里。</para></summary>
    public Func<string>? Explain;
}

/// <summary>明细列表里的一项下面的可选动作（第 3 层，如「导航」「传送」）。</summary>
public sealed class MenuAction
{
    public string Name = "";
    /// <summary>执行体。**自己负责发声**（动作要说什么只有它知道）；菜单不替它播报。</summary>
    public Action Run = () => { };
}

/// <summary>
/// 设置菜单第 2/3 层的通用明细列表：谁都可以当列表来源（剧情站点 = 当前章节的站点，
/// 章节宝箱概览 = 某一类的箱子，打坐点概览 = 这一回的打坐点）。抽出来的原因：加第二个列表时不想再复制一份
/// ↑↓ 翻项 / 回车进动作 / 退格返回 的按键代码——两份按键代码 = 两套行为，早晚分叉。
/// </summary>
public sealed class MenuList
{
    /// <summary>列表名（进列表时念）。</summary>
    public string Title = "";
    /// <summary>进列表时接在标题后面的摘要（如"共49个，已开46个"）。空列表时它同时是"为什么进不去"。</summary>
    public string Header = "";
    public List<MenuListItem> Items = new();
}
