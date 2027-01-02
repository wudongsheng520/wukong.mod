using CommB1;
using ResB1;

namespace WkAccess.A11yMod.Loot;

internal static class RewardRules
{
    // Reviewed single-item rolls for build 21393610. Require the original rates too.
    private static readonly Dictionary<int, (int Item, DropRollType Kind, int Group, int Rate)> _rules = new()
    {
        [8101] = (6012, DropRollType.GuaranteeDrop, 500, 500),
        [8103] = (6001, DropRollType.GuaranteeDrop, 500, 500),
        [8105] = (6004, DropRollType.GuaranteeDrop, 500, 500),
        [8107] = (6005, DropRollType.GuaranteeDrop, 500, 500),
        [8108] = (6017, DropRollType.GuaranteeDrop, 500, 500),
        [8109] = (6006, DropRollType.GuaranteeDrop, 500, 500),
        [8110] = (6007, DropRollType.GuaranteeDrop, 500, 500),
        [8111] = (6015, DropRollType.GuaranteeDrop, 500, 500),
        [8112] = (6018, DropRollType.GuaranteeDrop, 500, 500),
        [8201] = (2325, DropRollType.GuaranteeDrop, 210, 0),
        [8202] = (2326, DropRollType.GuaranteeDrop, 210, 0),
        [8203] = (2327, DropRollType.GuaranteeDrop, 210, 0),
        [10502] = (17003, DropRollType.All, 10000, 500),
        [51051] = (3003, DropRollType.All, 10000, 900),
        [52051] = (3003, DropRollType.All, 10000, 500),
        [92015] = (17007, DropRollType.GuaranteeDrop, 360, 360),
        [92020] = (17011, DropRollType.GuaranteeDrop, 1800, 1800),
        [92026] = (17005, DropRollType.GuaranteeDrop, 240, 0),
        [92029] = (2308, DropRollType.GuaranteeDrop, 360, 0),
        [92040] = (2320, DropRollType.GuaranteeDrop, 180, 0),
        [92042] = (2321, DropRollType.GuaranteeDrop, 240, 0),
        [92043] = (17003, DropRollType.GuaranteeDrop, 810, 0),
        [92054] = (16025, DropRollType.GuaranteeDrop, 360, 0),
        [92073] = (16032, DropRollType.GuaranteeDrop, 360, 0),
        [92074] = (16033, DropRollType.GuaranteeDrop, 360, 0),
        [92075] = (16034, DropRollType.GuaranteeDrop, 100, 0),
        [92076] = (16034, DropRollType.GuaranteeDrop, 360, 0),
        [92077] = (16027, DropRollType.GuaranteeDrop, 240, 0),
        [92078] = (16035, DropRollType.GuaranteeDrop, 360, 0),
        [92079] = (16036, DropRollType.GuaranteeDrop, 100, 0),
        [92080] = (16036, DropRollType.GuaranteeDrop, 100, 0),
        [92081] = (16037, DropRollType.GuaranteeDrop, 360, 0),
        [951011] = (3003, DropRollType.All, 10000, 300),
        [951012] = (3003, DropRollType.All, 10000, 900),
        [951021] = (3003, DropRollType.All, 10000, 450),
        [951022] = (3003, DropRollType.All, 10000, 900),
        [951031] = (3003, DropRollType.All, 10000, 600),
        [951032] = (3003, DropRollType.All, 10000, 900),
        [951041] = (3003, DropRollType.All, 10000, 750),
        [951042] = (3003, DropRollType.All, 10000, 900),
        [952011] = (3003, DropRollType.All, 10000, 100),
        [952012] = (3003, DropRollType.All, 10000, 500),
        [952021] = (3003, DropRollType.All, 10000, 150),
        [952022] = (3003, DropRollType.All, 10000, 500),
        [952031] = (3003, DropRollType.All, 10000, 250),
        [952032] = (3003, DropRollType.All, 10000, 500),
        [952041] = (3003, DropRollType.All, 10000, 350),
        [952042] = (3003, DropRollType.All, 10000, 500),
    };

    internal static CommDropRuleDesc ForRoll(CommDropRuleDesc rule)
    {
        if (!_rules.TryGetValue(rule.DropId, out var expected) ||
            rule.RollType != expected.Kind || rule.GroupDropRate != expected.Group ||
            rule.RandDrop.Count != 1) return rule;

        var item = rule.RandDrop[0];
        if (item.ItemId != expected.Item || item.MinNum != 1 || item.MaxNum != 1 ||
            item.Rate != expected.Rate) return rule;

        var copy = rule.Clone();
        if (ReferenceEquals(rule, copy) || ReferenceEquals(item, copy.RandDrop[0])) return rule;
        copy.GroupDropRate = 10000;
        if (expected.Kind == DropRollType.All) copy.RandDrop[0].Rate = 10000;
        return copy;
    }

    // The native unit result has already merged duplicates and applied equipment bonuses.
    internal static AwardList ForKill(AwardList original, int expId, int spiritId, bool exp, bool spirit)
    {
        if ((!exp && !spirit) || expId <= 0 || spiritId <= 0 || expId == spiritId) return original;
        int experience = -1, will = -1;
        for (int i = 0; i < original.Awards.Count; i++)
        {
            var entry = original.Awards[i];
            if (exp && entry.Id == expId)
            {
                if (experience >= 0) return original;
                experience = i;
            }
            else if (spirit && entry.Id == spiritId)
            {
                if (will >= 0) return original;
                will = i;
            }
            else continue;
            if (entry.Num <= 0 || entry.Num > int.MaxValue / 2) return original;
        }
        if (experience < 0 && will < 0) return original;
        var copy = original.Clone();
        if (experience >= 0) copy.Awards[experience].Num *= 2;
        if (will >= 0) copy.Awards[will].Num *= 2;
        return copy;
    }
}
