using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CoopBots;

public static partial class BotRuntime
{
    private const int MaxRejectedActions = 3;
    private static readonly Dictionary<Player, (int Turn, int Count)> Rejections = new();
    private static (PlayCardAction Action, int Turn)? submittedCard;

    internal static bool HoldsCard(Player player, CardModel card)
        => player.PlayerCombatState is { } state && state.Hand.Cards.Any(c => ReferenceEquals(c, card))
            && ReferenceEquals(card.Owner, player);

    private static bool CanAct(Player player, ActionQueueSet queues)
        => AutoPilot.Drives(player.NetId) && player.Creature.IsAlive
            && player.PlayerCombatState?.Phase == PlayerTurnPhase.Play
            && !CombatManager.Instance.IsPlayerReadyToEndTurn(player)
            && !queues.ActionQueueIsPaused(player.NetId);

    // Also called after a deferred turn-start ACK. Validate the actual
    // network binding, not just the printed name or the deck (generated
    // combat cards need not be in the deck).
    internal static bool TryBindCard(CombatState combat, ActionQueueSet queues, Player player,
        BotBrain.CombatMove move, [NotNullWhen(true)] out PlayCardAction? action, PlayCardAction? prepared = null)
    {
        action = null;
        var card = move.Card;
        string reason;
        try
        {
            if (!ReferenceEquals(player.Creature.CombatState, combat) || !CanAct(player, queues))
                reason = "seat unavailable";
            else if (!HoldsCard(player, card)) reason = "card left hand";
            else if (!NetCombatCardDb.Instance.TryGetCardId(card, out var id)
                || !NetCombatCardDb.Instance.TryGetCard(id, out var live) || !ReferenceEquals(card, live))
                reason = "missing combat card binding";
            else if (move.Target is { } target && (target.CombatId is not { } targetId
                || !ReferenceEquals(combat.GetCreature(targetId), target)))
                reason = "target left combat";
            else if (prepared is not null && (!ReferenceEquals(prepared.Player, player)
                || prepared.CardModelId != card.Id || prepared.NetCombatCard.CombatCardIndex != id
                || prepared.TargetId != move.Target?.CombatId))
                reason = "prepared action changed";
            else if (!card.CanPlayTargeting(move.Target)) reason = "card no longer playable";
            else
            {
                action = prepared ?? new PlayCardAction(card, move.Target);
                return true;
            }
        }
        catch (Exception error)
        {
            reason = $"card validation failed: {error.GetBaseException().Message}";
        }
        RejectCombatAction(combat, player, $"{reason} card={card.Id.Entry}");
        return false;
    }

    private static void ReplanFromLiveBoard(string reason)
    {
        BotChoicePlanSync.CancelPending();
        BotTurnStartChoiceSync.CancelPending();
        ResetHotPlanner();
        KernelPlanner.DiscardCurrentPlan(reason);
        _planStartedAt = 0;
        _idleLast = false;
        BotCooperation.LastAction = "";
    }

    internal static void RejectCombatAction(CombatState combat, Player player, string reason)
    {
        if (!ReferenceEquals(_combatIdentity, combat)) return;
        ReplanFromLiveBoard(reason);
        if (player.PlayerCombatState is not { } state) return;
        var count = Rejections.TryGetValue(player, out var last) && last.Turn == state.TurnNumber ? last.Count + 1 : 1;
        Rejections[player] = (state.TurnNumber, count);
        Log.Warn($"CoopBots action rejected: seat={player.NetId} turn={state.TurnNumber} attempt={count} "
            + $"reason={reason} hand=[{string.Join(',', state.Hand.Cards.Select(card => card.Id.Entry))}]");
    }

    internal static bool RepeatedlyRejected(Player player)
        => Rejections.TryGetValue(player, out var last) && last.Turn == player.PlayerCombatState?.TurnNumber
            && last.Count >= MaxRejectedActions;

    internal static bool TryEndRejectedTurn(ActionQueueSynchronizer synchronizer, IReadOnlyList<Player> eligible,
        bool humansFinished)
    {
        if (!humansFinished || eligible.FirstOrDefault(RepeatedlyRejected) is not { } stuck) return false;
        EndSeatTurn(synchronizer, stuck);
        Log.Warn($"CoopBots repeated an unplayable plan; ending only seat={stuck.NetId} turn={stuck.PlayerCombatState!.TurnNumber}.");
        return true;
    }

    private static void EndSeatTurn(ActionQueueSynchronizer synchronizer, Player player)
    {
        var end = new EndPlayerTurnAction(player, player.PlayerCombatState!.TurnNumber);
        EnqueueAs.Invoke(synchronizer, new object[] { end, player.NetId });
        BotCooperation.LastAction = $"{AutoPilot.Label(player.NetId)}：结束回合";
        _lastProgressAt = ClockMs;
    }

    // An explicit one-turn escape for the host. Do not take over a human
    // (even a delegated one), clear a queue, or interrupt a running choice.
    internal static bool CanEndBotTurns(RunManager manager, RunState state)
        => BotCooperation.Gate.Paused && RunAuthority.IsSubmittingPeer(manager)
            && manager.NetService.IsConnected && CombatManager.Instance.IsInProgress
            && !CombatManager.Instance.IsPaused && !CombatManager.Instance.IsEnding
            && manager.ActionQueueSynchronizer.CombatState == ActionSynchronizerCombatState.PlayPhase
            && manager.ActionExecutor.CurrentlyRunningAction is null && manager.ActionQueueSet.IsEmpty
            && _combatIdentity is CombatState combat && ReferenceEquals(combat.RunState, state)
            && BotCooperation.HumansFinished(state)
            && state.Players.Any(p => BotRegistry.IsBot(p.NetId) && CanAct(p, manager.ActionQueueSet));

    internal static void EndBotTurns()
    {
        try
        {
            var manager = RunManager.Instance;
            if (manager.DebugOnlyGetState() is not { } state || !CanEndBotTurns(manager, state)) return;
            var bots = state.Players.Where(p => BotRegistry.IsBot(p.NetId) && CanAct(p, manager.ActionQueueSet)).ToArray();
            ResumeAfterPause();
            foreach (var bot in bots) EndSeatTurn(manager.ActionQueueSynchronizer, bot);
            BotCooperation.Gate.TogglePause();
            Log.Info($"CoopBots host ended {bots.Length} bot turn(s) from the pause panel.");
        }
        catch (Exception error) { Report(error); }
    }

    internal static void EnqueueBoundCard(ActionQueueSynchronizer synchronizer, PlayCardAction action)
    {
        int turn = action.Player.PlayerCombatState!.TurnNumber;
        EnqueueAs.Invoke(synchronizer, new object[] { action, action.OwnerId });
        submittedCard = (action, turn);
    }

    // v0.115 can cancel a card at enqueue time after opening its empty-queue
    // task, without adding it to a queue or popping it. Ask the game's own
    // all-queues-empty check to settle that task. Never pop or unpause actions.
    private static readonly System.Reflection.MethodInfo? CheckQueuesEmpty =
        AccessTools.Method(typeof(ActionQueueSet), "CheckIfQueuesEmpty", Type.EmptyTypes);

    internal static bool WaitingForActions(RunManager manager, ICombatState? combat)
    {
        if (manager.ActionExecutor.CurrentlyRunningAction is not null) return true;
        if (combat is CombatState current) ObserveSubmittedCard(current, manager.ActionQueueSet);
        return manager.ActionExecutor.CurrentlyRunningAction is not null || !manager.ActionQueueSet.IsEmpty;
    }

    internal static void ObserveSubmittedCard(CombatState combat, ActionQueueSet queues)
    {
        if (submittedCard is not { } submitted) return;
        var action = submitted.Action;
        if (action.State is not (GameActionState.Canceled or GameActionState.Finished)) return;
        submittedCard = null;
        if (action.State == GameActionState.Canceled && !queues.IsEmpty)
            CheckQueuesEmpty?.Invoke(queues, null);
        if (action.Player.PlayerCombatState?.TurnNumber != submitted.Turn
            || !ReferenceEquals(action.Player.Creature.CombatState, combat)) return;
        // ExecuteAction returns normally if the card left the hand while
        // queued. Only a real play creates the native choice context.
        if (action.PlayerChoiceContext is null || action.Exception is not null)
        {
            BotTurnStartChoiceSync.CancelRejectedCard(action);
            RejectCombatAction(combat, action.Player,
                $"native {action.State} without a successful play card={action.CardModelId.Entry} action={action.Id}");
            return;
        }
        Rejections.Remove(action.Player);
        if (TurnState.TryGetValue(action.OwnerId, out var progress) && progress.Turn == submitted.Turn)
            TurnState[action.OwnerId] = (progress.Turn, progress.Actions + 1);
    }
}
