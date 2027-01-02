using System.Resources;
using WkAccess.A11y;

namespace WkAccess.A11yMod.Loot;

[Flags]
internal enum Bonus { None = 0, Rare = 1, Exp = 2, Spirit = 4 }

internal static class RewardOptions
{
    private static readonly ResourceManager _labels = new("WkAccess.BM.Locale.LootStrings", typeof(RewardOptions).Assembly);
    private static readonly Bonus[] _options = { Bonus.Rare, Bonus.Exp, Bonus.Spirit };
    private static Bonus _saved;
    private static volatile Bonus _enabled;
    internal static bool Active(Bonus option) => (_enabled & option) != 0;
    private static string Text(string key) => _labels.GetString(key) ?? throw new MissingManifestResourceException(key);

    internal static SettingGroup CreateGroup()
    {
        _saved = _enabled = Bonus.None;
        var group = new SettingGroup { Name = Text("Group"), HideItemIndex = true };
        foreach (var option in _options)
        {
            group.Items.Add(new SettingDef
            {
                Key = "loot.v1." + option, Name = Text(option.ToString()), Kind = SettingKind.Bool,
                DefaultBool = false, ReadBool = () => Active(option),
                ApplyBoolFromConfig = on => { if (on) _saved |= option; },
                VetoSetBool = on => on ? Check(option) : null,
                ApplyBool = on => _enabled = on ? _enabled | option : _enabled & ~option
            });
        }
        return group;
    }

    // Restore only after the loader has cleared previous Harmony registrations.
    internal static void Start(Harmony harmony)
    {
        RewardHooks.Start(harmony);
        foreach (var option in _options)
        {
            if ((_saved & option) == 0) continue;
            var problem = Check(option);
            if (problem == null) _enabled |= option;
            else A11yTolk.Speak(Text(option.ToString()) + "，" + problem);
        }
    }

    internal static void Stop()
    {
        _saved = _enabled = Bonus.None;
        RewardHooks.Stop();
    }

    private static string? Check(Bonus option)
    {
        try
        {
            var reason = RewardHooks.Prepare(option);
            if (reason == null) return null;
            A11yLog.Warning($"[Loot] {option} blocked: {reason}");
            return Text(reason);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Loot] Cannot enable {option}: {ex}");
            return Text("Error");
        }
    }

    internal static void Disable(Bonus options, Exception? error = null)
    {
        var previous = _enabled & options;
        if (previous == Bonus.None) return;
        _enabled &= ~options;
        A11yLog.Warning($"[Loot] Disabled {previous}: {error?.ToString() ?? "patch conflict"}");
        var names = _options.Where(o => (previous & o) != 0).Select(o => Text(o.ToString()));
        A11yTolk.Speak(string.Join("、", names) + "，" + Text(error == null ? "Conflict" : "Error"));
    }
}
