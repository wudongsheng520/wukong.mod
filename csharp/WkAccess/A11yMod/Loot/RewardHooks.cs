using System.Reflection;
using CommB1;
using CsB1;
using ResB1;

namespace WkAccess.A11yMod.Loot;

internal static class RewardHooks
{
    private const Bonus Multipliers = Bonus.Exp | Bonus.Spirit;
    private static Harmony? _harmony;
    private static readonly HashSet<MethodInfo> _scopes = new();
    private static MethodInfo? _roll, _kill, _bonuses;
    private static PropertyInfo? _manager;
    [ThreadStatic] private static GamePlayer? _roller;

    internal static void Start(Harmony harmony) => _harmony = harmony;

    internal static void Stop()
    {
        // ModMain unpatches this owner after disabling all modules.
        _harmony = null;
        _scopes.Clear();
        _roll = _kill = _bonuses = null;
        _manager = null;
        _roller = null;
    }

    private static bool ExternalPak(string root)
    {
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (dir.Name.Equals("b1", StringComparison.OrdinalIgnoreCase))
                return File.Exists(Path.Combine(dir.FullName, "Content", "Paks", "~mods", "GuaranteedRareItemDropRates_P.pak"));
        return false;
    }

    private static MethodInfo Target(Type type, string name, params Type[] args) =>
        AccessTools.DeclaredMethod(type, name, args) ?? throw new MissingMethodException(type.FullName, name);

    private static MethodInfo Handler<TRequest,TResponse>(string name) =>
        Target(typeof(CSRpc), name, typeof(GamePlayer), typeof(TRequest), typeof(TResponse));

    private static bool Occupied(MethodBase method)
    {
        var info = Harmony.GetPatchInfo(method);
        return info != null && (info.Owners.Any(owner => owner != _harmony?.Id) ||
            info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                .Any(p => p.PatchMethod.DeclaringType != typeof(RewardHooks)));
    }

    private static HarmonyMethod Callback(string name) => new(typeof(RewardHooks), name);

    internal static string? Prepare(Bonus option)
    {
        if (_harmony == null) return "Error";
        var assembly = typeof(CSRpc).Assembly;
        if (assembly.ManifestModule.ModuleVersionId != new Guid("64ac5451-3e83-486d-b18a-128163a8971c") ||
            typeof(AwardList).Module.ModuleVersionId != new Guid("3ced0fe6-3455-4adb-9501-636b0db4fc87"))
            return "Version";

        var unit = Handler<CSMsgBagDropUnitAwardReq, CSMsgBagDropUnitAwardRes>(nameof(CSRpc.HandleBagDropUnitAwardReq));
        if (Occupied(unit)) return "Conflict";
        if (option != Bonus.Rare)
        {
            var bonuses = Target(typeof(CSRpc), nameof(CSRpc.AppendBuffAdditionDrop), typeof(GamePlayer), typeof(List<ItemOne>));
            if (Occupied(bonuses)) return "Conflict";
            if (_kill == null)
            {
                _bonuses = bonuses;
                _harmony.Patch(unit, postfix: Callback(nameof(AfterKill)));
                _kill = unit;
            }
            return null;
        }

        if (ExternalPak(AppDomain.CurrentDomain.BaseDirectory)) return "External";
        var collect = Handler<CSMsgBagDropCollectionAwardReq, CSMsgBagDropCollectionAwardRes>(nameof(CSRpc.HandleBagDropCollectionAwardReq));
        var common = Handler<CSMsgBagCommDropReq, CSMsgBagCommDropRes>(nameof(CSRpc.HandleBagCommDropReq));
        var roll = Target(assembly.GetType("b1.DropUtil", true)!, "CalcRandonAwardList",
            typeof(CommDropRuleDesc), assembly.GetType("b1.IDropParam", true)!);
        if (Occupied(collect) || Occupied(common) || Occupied(roll)) return "Conflict";
        _manager = assembly.GetType("b1.PlayerDropParam", true)!.GetProperty("PlayerMgr");
        if (_manager?.PropertyType != typeof(PlayerDataMgr)) return "Version";
        foreach (var handler in new[] { unit, collect, common })
        {
            if (_scopes.Contains(handler)) continue;
            _harmony.Patch(handler, prefix: Callback(nameof(Enter)), finalizer: Callback(nameof(Leave)));
            _scopes.Add(handler);
        }
        if (_roll == null)
        {
            _harmony.Patch(roll, prefix: Callback(nameof(BeforeRoll)));
            _roll = roll;
        }
        return null;
    }

    private static bool Local(CSRpc rpc, GamePlayer player) =>
        FThreading.IsInGameThread() && player != null && ReferenceEquals(player, GSG.GamePlayer) &&
        ReferenceEquals(rpc, player.Rpc) && GSG.Context != null && GSG.IsPlayerReady() &&
        player.IsLocalPlayer() && player.RoleData?.RoleCs?.Bag != null;

    // Scope random rolls to these three RPCs. Restore the outer owner even on exceptions.
    private static void Enter(CSRpc __instance, GamePlayer __0, MethodBase __originalMethod, out GamePlayer? __state)
    {
        __state = _roller;
        _roller = null;
        if (!RewardOptions.Active(Bonus.Rare)) return;
        try
        {
            if (!Local(__instance, __0)) return;
            if (Occupied(__originalMethod) || Occupied(_roll!)) RewardOptions.Disable(Bonus.Rare);
            else _roller = __0;
        }
        catch (Exception ex) { RewardOptions.Disable(Bonus.Rare, ex); }
    }

    private static void Leave(GamePlayer? __state) => _roller = __state;

    private static void BeforeRoll(ref CommDropRuleDesc __0, object __1)
    {
        if (_roller == null || !RewardOptions.Active(Bonus.Rare) || __0 == null) return;
        try
        {
            if (_manager!.DeclaringType == __1?.GetType() &&
                _manager.GetValue(__1) is PlayerDataMgr data && ReferenceEquals(data.Player, _roller) &&
                ReferenceEquals(_roller, GSG.GamePlayer))
                __0 = RewardRules.ForRoll(__0);
        }
        catch (Exception ex) { RewardOptions.Disable(Bonus.Rare, ex); }
    }

    // Work on the successful unit response only. Never call GainItem or patch the shared buff routine.
    private static void AfterKill(CSRpc __instance, GamePlayer __0, CSMsgBagDropUnitAwardRes __2, MsgErrCode __result)
    {
        if (!RewardOptions.Active(Multipliers) || __result != MsgErrCode.ErrSuccess || __2?.AwardList == null) return;
        try
        {
            if (!Local(__instance, __0)) return;
            if (Occupied(_kill!) || Occupied(_bonuses!))
            {
                RewardOptions.Disable(Multipliers);
                return;
            }
            __2.AwardList = RewardRules.ForKill(__2.AwardList, GameDBRuntime.GetItemIdByType(ItemType.Exp),
                GameDBRuntime.GetSpiritItemId(MoneyType.Spirit), RewardOptions.Active(Bonus.Exp), RewardOptions.Active(Bonus.Spirit));
        }
        catch (Exception ex) { RewardOptions.Disable(Multipliers, ex); }
    }
}
