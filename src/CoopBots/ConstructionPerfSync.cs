using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace CoopBots;

public sealed class BotConstructionPerfMessage : INetMessage, IRunLocationTargetedMessage
{
    public bool Request;
    public int Tier;
    public bool HostHandedOver;
    // Previous clients send zero in the unused tier of a request and expect
    // exactly bool / int / RunLocation. Negotiate host-seat mirroring in that int.
    internal const int HostSeatFlag = 1 << 8;
    public RunLocation Location { get; set; }
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => true;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;
    public void Serialize(PacketWriter writer)
    {
        writer.WriteBool(Request);
        writer.WriteInt(HostHandedOver ? Tier | HostSeatFlag : Tier);
        writer.Write(Location);
    }
    public void Deserialize(PacketReader reader)
    {
        Request = reader.ReadBool();
        var value = reader.ReadInt();
        HostHandedOver = !Request && (value & HostSeatFlag) != 0;
        Tier = Request ? value : value & ~HostSeatFlag;
        Location = reader.Read<RunLocation>();
    }
}

// Synthetic reward/card choices are replayed on every peer. Precision must be
// the host's tier, independent of machine speed and task completion order.
internal static class ConstructionPerfSync
{
    private static RunManager? manager;
    private static RunLocationTargetedMessageBuffer? buffer;
    private static TaskCompletionSource? ready;
    private static long nextRequest;
    private static KernelCombatPlanner.TournamentPerf hostTier;
    internal static KernelCombatPlanner.TournamentPerf Tier => ready is { Task.IsCompletedSuccessfully: true }
        ? hostTier : KernelCombatPlanner.Perf;
    internal static void Initialize(RunManager instance)
    {
        buffer?.UnregisterMessageHandler<BotConstructionPerfMessage>(Receive);
        ready?.TrySetCanceled(); manager = instance; nextRequest = 0;
        AutoPilot.ObserveHostSeat(null);
        ready = instance.NetService.Type == NetGameType.Client
            ? new(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        buffer = instance.RunLocationTargetedBuffer;
        buffer.RegisterMessageHandler<BotConstructionPerfMessage>(Receive);
        Tick();
    }
    internal static async Task EnsureAsync(CancellationToken cancellation)
    {
        if (ready is null || ready.Task.IsCompletedSuccessfully) return;
        Tick();
        await ready.Task.WaitAsync(cancellation);
    }
    internal static void Tick()
    {
        if (ready is null || ready.Task.IsCompleted || Environment.TickCount64 < nextRequest) return;
        nextRequest = Environment.TickCount64 + 2000;
        manager!.NetService.SendMessage(new BotConstructionPerfMessage {
            Request = true, Tier = BotConstructionPerfMessage.HostSeatFlag,
            Location = manager.RunLocationTargetedBuffer.CurrentLocation });
    }
    private static void Receive(BotConstructionPerfMessage message, ulong sender)
    {
        if (manager is null) return;
        if (manager.NetService.Type == NetGameType.Host && message.Request)
        {
            manager.NetService.SendMessage(new BotConstructionPerfMessage {
                Tier = (int)KernelCombatPlanner.Perf, HostHandedOver = message.Tier == BotConstructionPerfMessage.HostSeatFlag
                    && AutoPilot.IsAutopiloted(manager.NetService.NetId), Location = message.Location }, sender);
            return;
        }
        if (manager.NetService is not NetClientGameService client
            || !AcceptHost(sender, client.HostNetId, message.Request, message.Tier)) return;
        hostTier = (KernelCombatPlanner.TournamentPerf)message.Tier;
        AutoPilot.ObserveHostSeat(message.HostHandedOver ? sender : null);
        ready?.TrySetResult();
        Log.Info($"CoopBots construction precision synchronized: {hostTier}");
    }
    internal static bool AcceptHost(ulong sender, ulong host, bool request, int tier)
        => sender == host && !request && Enum.IsDefined(typeof(KernelCombatPlanner.TournamentPerf), tier);
}
