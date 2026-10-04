namespace WkAccess.BM.UI;

/// <summary>
/// 披挂页（EquipMain）槽位布局 — 槽位索引 → 「槽位名 + 第几行第几格 + 该行格子数」。
/// 布局是固定 UI 设计（2026-08-27 用户肉眼确认 + EEquipSlotType 枚举实锤）：
///   第一行 武器/法宝/精魄（3 格）；第二行 头冠/衣甲/臂甲/腿甲（4 格）；
///   第三行 珍玩（槽 9~13，共 5 格；UI 里随进度解锁显示，锁着的格子不存在）；
///   第四行 葫芦+随身之物（5 格）。
/// 播报格式（用户定稿）："武器：柳木棍，一行一格，共三格"。
/// </summary>
public static class EquipLayout
{
    /// <summary>每行从左到右的槽位索引（EEquipSlotType 值；随身物品用 14~17 约定值）</summary>
    static readonly int[][] Rows =
    {
        new[] { (int)EEquipSlotType.EquipWeapon, (int)EEquipSlotType.EquipFabao, (int)EEquipSlotType.SoulSkill }, // 行1
        new[] { (int)EEquipSlotType.EquipHead, (int)EEquipSlotType.EquipUpwear,
                (int)EEquipSlotType.EquipArm, (int)EEquipSlotType.EquipFoot },                                   // 行2
        new[] { 9, 10, 11, 12, 13 },                                                                            // 行3 珍玩
        new[] { (int)EEquipSlotType.EquipHulu, 14, 15, 16, 17 },                                                // 行4 葫芦+随身
    };

    /// <summary>每行格子数（珍玩行 2026-10-04 由 2 改 5：原来按"当时只解锁了 2 格"写成 2，
    /// 实际 UI 的 JewelrySlotCon 有 5 个槽 BI_EquipSlotItem_9~13——见
    /// docs/archive-ue4ss/BUI.WidgetTree/BUI_EquipMain_C.txt:1400-1420，EEquipSlotType 里
    /// EquipAccessory=9、QuickItem=14 也正好圈出 9~13，游戏 UI 词表另有「珍玩·一~五」五条）</summary>
    static readonly int[] RowCounts = { 3, 4, 5, 5 };

    /// <summary>槽位名（游戏 UI 标题习惯：珍玩/随身物品）</summary>
    public static string SlotName(int idx) => idx switch
    {
        (int)EEquipSlotType.EquipHead => "头冠",
        (int)EEquipSlotType.EquipUpwear => "衣甲",
        (int)EEquipSlotType.EquipArm => "臂甲",
        (int)EEquipSlotType.EquipFoot => "腿甲",
        (int)EEquipSlotType.EquipWeapon => "武器",
        (int)EEquipSlotType.EquipFabao => "法宝",
        (int)EEquipSlotType.SoulSkill => "精魄",
        (int)EEquipSlotType.EquipHulu => "葫芦",
        >= 9 and <= 13 => "珍玩",
        >= 14 and <= 17 => "随身物品",
        _ => "装备",
    };

    /// <summary>槽位索引 → 行号/行内序号/该行格子数（均 1 起；找不到返回 null）</summary>
    public static (int Row, int Col, int RowCount)? Locate(int idx)
    {
        for (int r = 0; r < Rows.Length; r++)
        {
            var row = Rows[r];
            for (int c = 0; c < row.Length; c++)
                if (row[c] == idx)
                    return (r + 1, c + 1, RowCounts[r]);
        }
        return null;
    }

    /// <summary>布局尾缀："一行一格，共三格"（用户定稿格式）</summary>
    public static string PositionText(int idx)
    {
        var loc = Locate(idx);
        return loc == null ? "" : $"{loc.Value.Row}行{loc.Value.Col}格，共{loc.Value.RowCount}格";
    }

    /// <summary>随身之物槽位 → 手柄方向键（2026-08-27 用户实机确认：披挂页最后一排
    /// 从左往右 = 上/右/下/左；Position 0~3 即 UI 左→右顺序——HUD 列表
    /// VIMShortcutItem.InitItemList 按 Position switch 绑定 1~4 号槽实锤）。
    /// 战斗里按住 LT + 该方向键即直接使用对应格子的物品。</summary>
    static readonly string[] ShortcutDir = { "上", "右", "下", "左" };

    /// <summary>随身之物 Position → "上/右/下/左"；越界返回 null（调用方省略方向尾缀）。</summary>
    public static string? ShortcutDirection(int pos)
        => pos >= 0 && pos < ShortcutDir.Length ? ShortcutDir[pos] : null;
}
