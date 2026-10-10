using CommB1;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 修行页天赋「学不学得起」的句尾补报（2026-10-11 用户要求）。
///
/// <para><b>要解决什么</b>：天赋树上有些条目是"未学习 + 有前置条件"（屏幕上那条连线的那一头
/// 还没学），焦点停在它上面按 Y 只念得出"名字。描述"，听起来和能学的条目一模一样 ——
/// 玩家既不知道卡在哪，也不知道现在到底能不能学。用户原话：
/// "按 y 键的描述播报能再最后面播报一句前置条件，如果已经可以学习了，但未学习，
/// 则最后面播报可学习"。</para>
///
/// <para><b>判断一律用游戏自己的函数，本类只负责翻译成人话</b>：
/// <c>GSG.GamePlayer.ActorHelper.IsTalentUnlockable(id, result)</c> ——
/// 屏幕上那个天赋图标亮不亮（能不能按确定学）走的就是这一句
/// （反编译实锤：<c>_decomp-b1ui/CommB1/PlayerActor.cs:437-524</c> 的
/// <c>CheckTalentUnlockable</c>，调用点 <c>B1UI.GSUI/VITalentItem.cs:147-150</c>）。
/// 它按固定顺序只看<b>第一条</b>不满足的条件，顺序是：
/// 隐藏 → 已满级 → 根器未解锁 → 角色等级不够 → 前置天赋没学 → 前置法术没拿到 →
/// 解锁材料不够 → 灵光点不够。我们照抄这个顺序（＝照抄屏幕上那个"卡点"），
/// <b>只念一条</b>，不把一堆原因堆给玩家。</para>
///
/// <para><b>只管未学习的条目</b>（已学等级 0）：已学、已满级一个字不加
/// （用户原话是"未学习的天赋"）。已学等级直接取判断结果里的 <c>TalentCurLevel</c> ——
/// 那是游戏刚填进去的，不再另读一份（<c>PlayerActor.cs:454-457</c>）。</para>
///
/// <para><b>只管常规天赋</b>（<c>TalentSDesc.Type == Default</c>）：其它类型
/// （Suit 大圣遗物 / Legacy 棍法 / LegacyPassive）游戏自己不走这套门槛判断
/// （<c>PlayerActor.cs:503</c> 对非 Default 直接返回，状态会停在"可以学"），
/// 跟着念就会把"学都没学却报可学习"念出来 —— 宁可不念。</para>
///
/// <para><b>每一条的原话与数据来源</b>（玩家能听到的句子，一字不差）：
/// <list type="bullet">
/// <item>可以学 → <c>，可学习</c>（状态 <c>CanUnlock</c> 就是屏幕上的"能学"）</item>
/// <item>前置天赋没学 → <c>，前置条件：需要先学会 铜头铁臂、棍法精通</c>
///   （天赋表 <c>RequireTalentId</c> 里 <c>IsTalentActive</c> 为假的那些，名字与天赋树同一套解析）</item>
/// <item>角色等级不够 → <c>，前置条件：角色需要30级，现在26级</c>
///   （<c>RequirePlayerLevel</c> ＋ 结果里的 <c>CurrentLevel</c>）</item>
/// <item>本系（根器）没解锁 → <c>，前置条件：奇术需要先投入10点灵光点，现在6点</c>
///   （结果里的 <c>RankRequirePoint</c> / <c>CurrentRankCostPoint</c>；系名借
///   <see cref="SpellBuildAnnouncer.SpellTypeName"/> 那张现成的表，查不到就说"本系"）</item>
/// <item>前置法术没拿到 → <c>，前置条件：需要先获得 身外身法</c>
///   （<c>RequireSpellId</c> 里 <c>IsSpellExist</c> 为假的）</item>
/// <item>解锁材料不够 → <c>，前置条件：需要材料 玲珑内丹×3</c>
///   （升级配置 CostItem1/2/3，只用 <c>GetBagItemNum</c> 报<b>真缺</b>的那几样）</item>
/// <item>灵光点不够 → <c>，灵光点不足，需3点，现在1点</c>
///   （下一级 <c>CostTalentPoint</c> ／ <c>GetTalentPoint()</c>）</item>
/// <item>已学 / 已满级 / 隐藏条目 / 数据查不到 → 一个字不加</item>
/// </list></para>
///
/// <para><b>读不到时的口径（宁缺勿错）</b>：任何一步失手（名字解析不出来、配置缺失、异常）
/// 都不编内容 —— 能点名就点名，点不出名就退回一句不点名的说法
/// （如"前置条件：需要先学会前置天赋"），连这句都构不出来就返回 null，等于没加。
/// <b>绝不念本地化 key，也绝不念英文枚举名。</b></para>
///
/// <para><b>性能</b>：只在按 Y 的那一瞬间算一次（不是每帧、不是轮询），
/// 读的都是内存里的数据表与存档进度，没有文件/网络操作。</para>
/// </summary>
public static class TalentLearnGate
{
    /// <summary>
    /// 天赋条目的句尾补报（含前导逗号，如 <c>，可学习</c>）。
    /// <paramref name="talentId"/> &lt;= 0（当前焦点不是天赋）或不该补报时返回 null。
    /// </summary>
    public static string? Suffix(int talentId)
    {
        try
        {
            if (talentId <= 0) return null;
            var desc = GameDBRuntime.GetTalentSDesc(talentId);
            if (desc == null) return null;
            if (desc.Type != ResB1.TalentType.Default) return null;   // 非修行页常规天赋：游戏不走这套判断
            var actor = GSG.GamePlayer?.ActorHelper;
            if (actor == null) return null;

            var r = new TalentUnlockCheckReuslt();
            actor.IsTalentUnlockable(talentId, r);
            if (r.TalentCurLevel > 0) return null;                    // 已学（含满级）：只管未学习

            switch (r.Status)
            {
                case TalentUnlockStatus.CanUnlock:
                    return "，可学习";

                case TalentUnlockStatus.RequirePrevTalent:
                    return PrevTalentSuffix(desc, actor);

                case TalentUnlockStatus.PlayerLevelNotEnouth:
                    if (r.RequirePlayerLevel <= 0) return "，前置条件：角色等级不够";
                    return $"，前置条件：角色需要{r.RequirePlayerLevel}级，现在{r.CurrentLevel}级";

                case TalentUnlockStatus.RankLocked:
                    return RankSuffix(desc, r);

                case TalentUnlockStatus.RequireSpell:
                    return RequireSpellSuffix(desc, actor);

                case TalentUnlockStatus.ItemNotEnough:
                    return ItemSuffix(desc);

                case TalentUnlockStatus.TalentPointNotEnouth:
                    return PointSuffix(desc, actor);

                // LevelMax（已满级）/ Hidden（隐藏条目）/ Unknow（查不到）：不念
                default:
                    return null;
            }
        }
        catch { return null; }
    }

    /// <summary>前置天赋：把没学的那几个念出来；一个名字都解析不出来就不点名。</summary>
    static string PrevTalentSuffix(ResB1.TalentSDesc desc, PlayerActor actor)
    {
        var names = new List<string>();
        try
        {
            foreach (var reqId in desc.RequireTalentId)
            {
                if (actor.IsTalentActive(reqId)) continue;           // 学了的不念
                var nm = TalentName(reqId);
                if (!string.IsNullOrEmpty(nm)) names.Add(nm!);
            }
        }
        catch { }
        return names.Count > 0
            ? $"，前置条件：需要先学会 {string.Join("、", names)}"
            : "，前置条件：需要先学会前置天赋";
    }

    /// <summary>本系（根器）未解锁：本系要先累计投入 N 点灵光点，现在 M 点。</summary>
    static string RankSuffix(ResB1.TalentSDesc desc, TalentUnlockCheckReuslt r)
    {
        var who = SpellTypeName(desc.Id);
        if (string.IsNullOrEmpty(who)) who = "本系";
        if (r.RankRequirePoint <= 0) return $"，前置条件：{who}需要先投入灵光点";
        return $"，前置条件：{who}需要先投入{r.RankRequirePoint}点灵光点，现在{r.CurrentRankCostPoint}点";
    }

    /// <summary>前置法术：把没拿到的那几个念出来；一个名字都解析不出来就不点名。</summary>
    static string RequireSpellSuffix(ResB1.TalentSDesc desc, PlayerActor actor)
    {
        var names = new List<string>();
        try
        {
            foreach (var spellId in desc.RequireSpellId)
            {
                if (actor.IsSpellExist(spellId)) continue;            // 已有的不念
                var nm = SpellName(spellId);
                if (!string.IsNullOrEmpty(nm)) names.Add(nm!);
            }
        }
        catch { }
        return names.Count > 0
            ? $"，前置条件：需要先获得 {string.Join("、", names)}"
            : "，前置条件：需要先获得前置法术";
    }

    /// <summary>解锁材料不够：只报"背包里确实不够"的那几样（够的不念）。</summary>
    static string ItemSuffix(ResB1.TalentSDesc desc)
    {
        var parts = new List<string>();
        try
        {
            var cfg = GameDBRuntime.GetTalentLevelUpCfg(desc, 1);     // 未学习：要的就是第 1 级
            var need = GameDBRuntime.GetTalentUnlockNeedItem(cfg);
            var bag = GSG.GamePlayer?.BagHelper;
            if (need != null && bag != null)
            {
                foreach (var item in need)
                {
                    if (item == null || item.Id <= 0 || item.Num <= 0) continue;
                    if (bag.GetBagItemNum(item.Id) >= item.Num) continue;   // 够的不念
                    var nm = ItemName(item.Id);
                    if (string.IsNullOrEmpty(nm)) return "，前置条件：解锁材料不足";   // 名字读不到：不编
                    parts.Add($"{nm}×{item.Num}");
                }
            }
        }
        catch { }
        return parts.Count > 0
            ? $"，前置条件：需要材料 {string.Join("、", parts)}"
            : "，前置条件：解锁材料不足";
    }

    /// <summary>灵光点不够：需 N 点（下一级花费），现在 M 点（余额）。</summary>
    static string PointSuffix(ResB1.TalentSDesc desc, PlayerActor actor)
    {
        var cost = 0;
        try { cost = GameDBRuntime.GetTalentLevelUpCfg(desc, 1)?.CostTalentPoint ?? 0; } catch { }
        if (cost <= 0) return "，灵光点不足";
        var now = 0;
        try { now = actor.GetTalentPoint(); } catch { }
        return $"，灵光点不足，需{cost}点，现在{now}点";
    }

    /// <summary>天赋名（与天赋树同一套解析：本地化 key → 中文）。读不到返回 null。</summary>
    static string? TalentName(int talentId)
    {
        try { return B1WidgetResolvers.CleanEquipName(GameDBRuntime.GetTalentSDesc(talentId)?.Name); }
        catch { return null; }
    }

    /// <summary>法术名（SpellDesc.Name 是本地化 key）。读不到返回 null。</summary>
    static string? SpellName(int spellId)
    {
        try { return B1WidgetResolvers.CleanEquipName(GameDBRuntime.GetSpellDesc(spellId)?.Name); }
        catch { return null; }
    }

    /// <summary>道具名（ItemDesc.Name 是本地化 key）。读不到返回 null。</summary>
    static string? ItemName(int itemId)
    {
        try { return B1WidgetResolvers.CleanEquipName(GameDBRuntime.GetItemDesc(itemId)?.Name); }
        catch { return null; }
    }

    /// <summary>天赋所属分类的中文名（奇术/身法/毫毛/变身/根基/棍法…）。表与法术整备页共用
    /// （<see cref="SpellBuildAnnouncer.ResolveSpellTypeName"/> 那张 <c>_typeNames</c>）。
    /// <b>没解析出中文就返回空串</b>：那个方法查不到时会把英文枚举名原样还回来、
    /// 空值还会退成"法术"，两种都不是能念给玩家听的东西 —— 调用方据此改说"本系"。</summary>
    static string SpellTypeName(int talentId)
    {
        try
        {
            var raw = GameDBRuntime.GetTalentSpellType(talentId).ToString();
            var cn = SpellBuildAnnouncer.ResolveSpellTypeName(raw);
            return string.Equals(cn, raw, StringComparison.Ordinal) ? "" : cn;
        }
        catch { return ""; }
    }
}
