using System.Reflection;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

/// <summary>
/// Game 0.114 moved the per-seat merchant inventories from MerchantRoom onto
/// RunManager.MerchantSynchronizer. The fixtures still build one inventory per
/// seat; this registers it with a synchronizer for that run and installs the
/// synchronizer where the mod reads it.
/// </summary>
internal static class ShopFixtures
{
    private static readonly ConditionalWeakTable<IRunState, MerchantSynchronizer> Synchronizers = new();
    private static readonly PropertyInfo MerchantSynchronizerProperty =
        typeof(RunManager).GetProperty("MerchantSynchronizer")
        ?? throw new MissingMemberException(typeof(RunManager).FullName, "MerchantSynchronizer");

    internal static void Add(MerchantInventory inventory)
    {
        For(inventory.Player.RunState).SetMerchantInventory(inventory.Player, inventory);
        Use(inventory.Player.RunState);
    }

    internal static void Use(IRunState run)
    {
        var synchronizer = For(run);
        if (!ReferenceEquals(MerchantSynchronizerProperty.GetValue(RunManager.Instance), synchronizer))
            MerchantSynchronizerProperty.SetValue(RunManager.Instance, synchronizer);
    }

    private static MerchantSynchronizer For(IRunState run)
    {
        if (Synchronizers.TryGetValue(run, out var synchronizer)) return synchronizer;
        var net = new NetReplayGameService(1);
        var buffer = new RunLocationTargetedMessageBuffer(net);
        var actions = new ActionQueueSynchronizer(run, new ActionQueueSet(run.Players), buffer, net);
        synchronizer = new MerchantSynchronizer(net, run, buffer, new MapSelectionSynchronizer(net, actions, run), null);
        Synchronizers.Add(run, synchronizer);
        return synchronizer;
    }
}
