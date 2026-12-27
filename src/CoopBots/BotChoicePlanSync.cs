using System.Text.Json;
using CoopBots.Kernel;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Runs;

namespace CoopBots;

public sealed class BotChoicePlanMessage : INetMessage, IRunLocationTargetedMessage
{
    public int Sequence;
    public uint Action;
    public ulong Bot;
    public string Card = "", Payload = "";
    public bool Potion;
    public uint PotionIndex;
    public uint? Target;
    public bool Ack, Clear;
    public RunLocation Location { get; set; }
    public bool ShouldBroadcast => false;
    public bool ShouldBuffer => true;
    public NetTransferMode Mode => NetTransferMode.Reliable;
    public LogLevel LogLevel => LogLevel.Debug;
    public void Serialize(PacketWriter w)
    {
        w.WriteInt(Sequence); w.WriteUInt(Action); w.WriteULong(Bot); w.WriteString(Card); w.WriteString(Payload);
        w.WriteBool(Potion); w.WriteUInt(PotionIndex); w.WriteBool(Target.HasValue);
        if (Target.HasValue) w.WriteUInt(Target.Value);
        w.WriteBool(Ack); w.WriteBool(Clear); w.Write(Location);
    }
    public void Deserialize(PacketReader r)
    {
        Sequence = r.ReadInt(); Action = r.ReadUInt(); Bot = r.ReadULong(); Card = r.ReadString(); Payload = r.ReadString();
        Potion = r.ReadBool(); PotionIndex = r.ReadUInt(); Target = r.ReadBool() ? r.ReadUInt() : null;
        Ack = r.ReadBool(); Clear = r.ReadBool(); Location = r.Read<RunLocation>();
    }
}

internal static class BotChoicePlanSync
{
    private static RunManager? manager;
    private static BotChoicePlanMessage? installed;
    private static KernelChoice[] choices = [];
    private static int index, sequence;
    private static bool choiceDiverged;
    private static TeamCombatPlanner.Decision? pending;
    private static KernelCombatPlanner.PotionPlan? pendingPotion;
    private static CombatState? combat;
    private static long revision, sent, preparedAt;
    private static string stamp = "";
    private static uint? focus;
    private static readonly HashSet<ulong> waiting = new();
    private sealed class RemoteMenu(BotChoicePlanMessage message)
    {
        public readonly BotChoicePlanMessage Message = message;
        public readonly KernelChoice[] Choices = JsonSerializer.Deserialize<KernelChoice[]>(message.Payload) ?? [];
        public int Index;
        public bool Diverged;
    }
    private static readonly Dictionary<uint, RemoteMenu> remoteMenus = new();
    private static int lastReceivedSequence;
    private static ActionQueueSet? clientQueue;
    private static RunLocationTargetedMessageBuffer? buffer;

    internal static void Initialize(RunManager instance)
    {
        buffer?.UnregisterMessageHandler<BotChoicePlanMessage>(Receive);
        if (clientQueue is not null) clientQueue.ActionEnqueued -= ClientActionEnqueued;
        remoteMenus.Clear(); lastReceivedSequence = 0;
        manager = instance; installed = null; pending = null; pendingPotion = null; choices = []; index = sequence = 0; choiceDiverged = false; waiting.Clear();
        buffer = instance.RunLocationTargetedBuffer;
        buffer.RegisterMessageHandler<BotChoicePlanMessage>(Receive);
        clientQueue = instance.NetService.Type == NetGameType.Client ? instance.ActionQueueSet : null;
        if (clientQueue is not null) clientQueue.ActionEnqueued += ClientActionEnqueued;
        BotTurnStartChoiceSync.Initialize(instance);
    }
    private static void Receive(BotChoicePlanMessage message, ulong sender)
    {
        if (manager is null || !message.Location.Equals(manager.RunLocationTargetedBuffer.CurrentLocation)) return;
        if (manager.NetService.Type == NetGameType.Host)
        {
            if (message.Ack && installed?.Sequence == message.Sequence) waiting.Remove(sender);
            return;
        }
        if (message.Ack || manager.NetService is not NetClientGameService client || sender != client.HostNetId) return;
        if (!message.Clear && message.Bot == sender) AutoPilot.ObserveHostSeat(sender);
        if (ReceiveRemote(message))
            manager.NetService.SendMessage(new BotChoicePlanMessage { Ack = true, Sequence = message.Sequence, Location = message.Location });
    }

    internal static bool ReceiveRemote(BotChoicePlanMessage message)
    {
        if (message.Clear)
        {
            if (remoteMenus.TryGetValue(message.Action, out var prior) && prior.Message.Sequence == message.Sequence)
                remoteMenus.Remove(message.Action);
            lastReceivedSequence = Math.Max(lastReceivedSequence, message.Sequence);
            return false;
        }
        if (message.Sequence > lastReceivedSequence)
        {
            remoteMenus[message.Action] = new(message);
            lastReceivedSequence = message.Sequence;
        }
        return true; // A retransmission may need another ACK, even after execution.
    }

    private static void ClientActionEnqueued(GameAction action)
    {
        if (action.Id is not { } id || !remoteMenus.TryGetValue(id, out var menu)) return;
        action.AfterFinished += Retire;
        action.BeforeCancelled += Retire;
        void Retire(GameAction finished)
        {
            finished.AfterFinished -= Retire;
            finished.BeforeCancelled -= Retire;
            if (remoteMenus.GetValueOrDefault(id) == menu) remoteMenus.Remove(id);
        }
    }
    internal static bool Prepare(TeamCombatPlanner.Decision decision, CombatState state)
    {
        if (decision.Move.Choices is not { Count: > 0 } plan || manager is null) return true;
        if (pending == decision && installed?.Action == manager.ActionQueueSet.NextActionId && waiting.Count == 0)
        { pending = null; return true; }
        Cancel();
        pending = decision;
        return Install(state, plan, new() { Bot = decision.Player.NetId, Card = decision.Move.Card.Id.Entry });
    }
    internal static bool Prepare(KernelCombatPlanner.PotionPlan decision, CombatState state)
    {
        if (decision.Choices is not { Count: > 0 } plan || manager is null) return true;
        if (pendingPotion == decision && installed?.Action == manager.ActionQueueSet.NextActionId && waiting.Count == 0)
        { pendingPotion = null; return true; }
        Cancel();
        if (decision.Potion.Owner is not { } owner) return true;
        var slot = owner.GetPotionSlotIndex(decision.Potion);
        if (slot < 0) return true; // The runtime's live-belt check rejects this before enqueue.
        var target = decision.Target;
        if (target is null && decision.Potion.IsValidTarget(owner.Creature)) target = owner.Creature;
        pendingPotion = decision;
        // v0.111.0 PotionModel.OnUseWrapper removes the bottle before its menu.
        // Capture its slot/source now; UsePotionAction keeps slot/owner/target,
        // while KernelChoice.Owner is the independently choosing recipient.
        return Install(state, plan, new() { Bot = owner.NetId, Card = decision.Potion.Id.Entry,
            Potion = true, PotionIndex = (uint)slot, Target = target?.CombatId });
    }
    private static bool Install(CombatState state, IReadOnlyList<KernelChoice> plan, BotChoicePlanMessage message)
    {
        combat = state; revision = KernelSession.LiveRevision;
        stamp = KernelSession.CaptureLiveStamp(state); focus = BotCooperation.FocusTarget;
        installed = message; installed.Sequence = ++sequence; installed.Action = manager!.ActionQueueSet.NextActionId;
        installed.Payload = JsonSerializer.Serialize(plan); installed.Location = manager.RunLocationTargetedBuffer.CurrentLocation;
        choices = plan.ToArray(); index = 0; choiceDiverged = false; waiting.Clear();
        if (manager.NetService is NetHostGameService host)
            foreach (var peer in host.ConnectedPeers.Where(p => p.readyForBroadcasting)) waiting.Add(peer.peerId);
        manager.NetService.SendMessage(installed); sent = preparedAt = Environment.TickCount64;
        if (waiting.Count == 0) { pending = null; pendingPotion = null; return true; }
        return false;
    }
    internal static bool Resume(CombatState state, out TeamCombatPlanner.Decision? decision)
        => Resume(state, out decision, out _);
    internal static bool Resume(CombatState state, out TeamCombatPlanner.Decision? decision,
        out KernelCombatPlanner.PotionPlan? potion)
    {
        decision = null; potion = null;
        if (pending is null && pendingPotion is null || manager is null) return false;
        if (!ReferenceEquals(state, combat) || installed is null || !AutoPilot.Drives(installed.Bot)
            || choices.Any(choice => !AutoPilot.Drives(choice.Owner)) || revision != KernelSession.LiveRevision
            || installed?.Action != manager.ActionQueueSet.NextActionId || focus != BotCooperation.FocusTarget)
        { return AbandonPending(state, "planned choice changed before enqueue"); }
        // Equal card stats (even an identical hand stamp) do not give a
        // replacement copy the pending action's network identity.
        if (pending is { } play && !BotRuntime.HoldsCard(play.Player, play.Move.Card))
            return AbandonPending(state, $"planned card left hand before ACK: seat={play.Player.NetId} card={installed.Card}");
        if (manager.NetService is NetHostGameService host)
            waiting.IntersectWith(host.ConnectedPeers.Where(p => p.readyForBroadcasting).Select(p => p.peerId));
        if (waiting.Count == 0)
        {
            if (stamp != KernelSession.CaptureLiveStamp(state)) return AbandonPending(state, "planned choice live stamp changed before enqueue");
            decision = pending; potion = pendingPotion; return true;
        }
        // Retransmissions must not extend the original deadline. Never send
        // a paid action if peers may disagree about its immediate menu.
        if (Environment.TickCount64 - preparedAt >= 10_000)
        {
            var owner = pending?.Player ?? pendingPotion?.Potion.Owner;
            var reason = $"choice ACK timeout: source={installed.Card} action={installed.Action} missing={waiting.Count}";
            Cancel();
            if (owner is not null) BotRuntime.RejectCombatAction(state, owner, reason);
            else BotRuntime.NotifyPlannedChoiceDivergence(state, reason);
            return true; // stop this tick before selecting the same step again
        }
        if (Environment.TickCount64 - sent > 2000) { manager.NetService.SendMessage(installed!); sent = Environment.TickCount64; }
        return true;
    }
    private static bool AbandonPending(CombatState state, string detail)
    {
        Cancel();
        BotRuntime.NotifyPlannedChoiceDivergence(state, detail);
        return false;
    }
    internal static void CancelPending()
    {
        // The choice can be ACKed already and waiting for a second, turn-start ACK.
        // Once enqueued, native selection still needs the installed menu.
        if (pending is not null || pendingPotion is not null ||
            installed is not null && manager?.ActionQueueSet?.NextActionId == installed.Action)
            Cancel();
    }

    internal static void Cancel()
    {
        var prior = installed;
        pending = null; pendingPotion = null; installed = null; choices = []; waiting.Clear(); index = 0; choiceDiverged = false;
        if (prior is not null && manager?.ActionQueueSet?.NextActionId == prior.Action
            && manager.NetService.Type == NetGameType.Host)
            manager.NetService.SendMessage(new BotChoicePlanMessage { Sequence = prior.Sequence,
                Action = prior.Action, Clear = true, Location = prior.Location });
    }
    internal static IReadOnlyList<CardModel>? Select(Player player, IReadOnlyList<CardModel> options, int min, int max)
        => SelectMenu(player, options, min, max, null);

    internal static IReadOnlyList<CardModel>? SelectMenu(Player player, IReadOnlyList<CardModel> options,
        int min, int max, string? source)
    {
        // Events and initialization can ask for cards before an action executor exists.
        if ((installed is null && remoteMenus.Count == 0)
            || manager?.ActionExecutor?.CurrentlyRunningAction is not { } action) return null;
        if (manager.NetService?.Type == NetGameType.Client)
            return SelectRemote(action, player, options, min, max, source);
        return installed is null ? null : Resolve(installed, choices, ref index, ref choiceDiverged,
            action, player, options, min, max, source);
    }

    internal static IReadOnlyList<CardModel>? SelectRemote(GameAction action, Player player,
        IReadOnlyList<CardModel> options, int min, int max, string? source)
    {
        if (action.Id is not { } id || !remoteMenus.TryGetValue(id, out var menu)) return null;
        return Resolve(menu.Message, menu.Choices, ref menu.Index, ref menu.Diverged,
            action, player, options, min, max, source);
    }

    private static IReadOnlyList<CardModel>? Resolve(BotChoicePlanMessage installed, KernelChoice[] choices,
        ref int index, ref bool choiceDiverged, GameAction action, Player player,
        IReadOnlyList<CardModel> options, int min, int max, string? source)
    {
        if (installed.Potion)
        {
            if (action is not UsePotionAction potion || potion.Id != installed.Action || potion.OwnerId != installed.Bot) return null;
            if (potion.PotionIndex != installed.PotionIndex || potion.TargetId != installed.Target)
            {
                ChoiceDiverged(installed, ref choiceDiverged, ref index, choices.Length, action, "changed-potion-action-binding", $"plannedSlot={installed.PotionIndex} actualSlot={potion.PotionIndex} "
                    + $"plannedTarget={installed.Target} actualTarget={potion.TargetId}");
                return null;
            }
        }
        else if (action is not PlayCardAction card || card.Id != installed.Action || card.OwnerId != installed.Bot
            || card.CardModelId.Entry != installed.Card) return null;
        if (index >= choices.Length)
        {
            ChoiceDiverged(installed, ref choiceDiverged, ref index, choices.Length, action, "unexpected-choice", $"actualSource={source ?? "unknown"} actualBounds={min}..{max} "
                + $"actualOptions={JsonSerializer.Serialize(KernelChoice.MenuTokens(options))}");
            return null;
        }
        var choice = choices[index];
        if (installed.Potion && !choice.UsesHotChoiceKeys && (choice.Options is null || choice.MenuSource is null
            || source != installed.Card || choice.Source != installed.Card || source != choice.MenuSource))
        {
            ChoiceDiverged(installed, ref choiceDiverged, ref index, choices.Length, action, "changed-potion-choice-source", choice.MenuDifference(player.NetId, options, min, max, source));
            return null;
        }
        var result = choice.ResolveMenu(player.NetId, options, min, max, source);
        if (result is null)
        {
            // Invalidate the remaining transaction; the identical deterministic
            // fallback remains available on every peer when options changed.
            ChoiceDiverged(installed, ref choiceDiverged, ref index, choices.Length, action, "changed-choice-options", choice.MenuDifference(player.NetId, options, min, max, source));
            return null;
        }
        index++;
        return result;
    }

    private static void ChoiceDiverged(BotChoicePlanMessage installed, ref bool choiceDiverged, ref int index,
        int count, GameAction action, string reason, string detail)
    {
        index = count;
        if (choiceDiverged) return;
        choiceDiverged = true;
        Log.Warn($"CoopBots planned choice diverged: {reason}; using deterministic fallback. {detail}");
        var player = action is PlayCardAction card ? card.Player : (action as UsePotionAction)?.Player;
        BotRuntime.NotifyPlannedChoiceDivergence(player?.Creature.CombatState as CombatState,
            $"reason={reason} {(installed!.Potion ? "potion" : "card")}={installed.Card} action={installed.Action} {detail}");
    }
}
