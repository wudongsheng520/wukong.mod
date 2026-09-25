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
