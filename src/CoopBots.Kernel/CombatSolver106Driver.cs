using CombatSolver;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;

namespace CoopBots.Kernel;

internal sealed record CombatSolver106Decision(Player Player, CardModel? Card, Creature? Target,
    PotionModel? Potion, bool EndTurn, IReadOnlyList<KernelChoice>? Choices);

/// <summary>One live team request, one worker and one deadline shared by its seats.</summary>
internal sealed class CombatSolver106Driver
{
    private sealed record Request(CombatState Combat, int Round, uint Action, long InputRevision,
        uint? Focus, Player[] Seats, string Stamp, KernelDecisionRequest Budget, CancellationTokenSource Stop);
    private sealed record SeatResult(Player Seat, SolverResult? Result, Exception? Failure);

    private Request? current;
    private Task<List<SeatResult>>? work;
    private Task? retiring;
    internal bool IsSearching => current is not null;
    internal long ElapsedMs => (long)(current?.Budget.ElapsedMs ?? 0);
    internal int BudgetMs => current?.Budget.BudgetMs ?? 0;

    // null = still pending. An empty list hands this root to the party planner.
    internal IReadOnlyList<CombatSolver106Decision>? Poll(CombatState combat, IReadOnlyList<Player> seats,
        uint action, long inputRevision, uint? focus, int budgetMs, SolverDisplayNames? names = null)
    {
        if (current is { } prior && (!ReferenceEquals(combat, prior.Combat) || prior.Round != combat.RoundNumber
            || action != prior.Action || inputRevision != prior.InputRevision || focus != prior.Focus
            || budgetMs != prior.Budget.BudgetMs || !prior.Seats.SequenceEqual(seats)))
            Cancel();
        // Never overlap a retiring search with the next one.
        if (retiring is { IsCompleted: false } || work is { IsCompleted: false }) return null;
        retiring = null;
        if (current is null)
        {
            if (seats.Count == 0) return [];
            var budget = new KernelDecisionRequest(action, budgetMs, maxConcurrency: 1);
            var stamp = KernelSession.CaptureLiveStamp(combat);
            var inputs = new List<(Player Seat, CombatSolver106Host.SeatInputs Inputs)>();
            foreach (var seat in seats)
            {
                try { inputs.Add((seat, CombatSolver106Host.Capture(combat, seat, displayNames: names))); }
                catch (Exception error) { Report(seat, error); }
            }
            if (inputs.Count == 0) return [];
            var stop = new CancellationTokenSource();
            var token = stop.Token;
            current = new(combat, combat.RoundNumber, action, inputRevision, focus, seats.ToArray(), stamp, budget, stop);
            work = Task.Run(() => Solve(inputs, budget, token), token);
            return null;
        }

        var completed = current;
        current = null;
        try
        {
            var results = work!.GetAwaiter().GetResult();
            if (completed.Stamp != KernelSession.CaptureLiveStamp(combat))
                return null; // Next poll captures the settled board, including out-of-band mutations.
            var moves = new List<CombatSolver106Decision>();
            foreach (var result in results)
            {
                if (result.Failure is { } failure) { Report(result.Seat, failure); continue; }
                try
                {
                    var plan = result.Result!;
                    if (CombatSolver106Plan.ResolveFirstAction(combat, result.Seat,
                        plan.StartTurnNumber, plan.BestNode.Actions) is not { } first) continue;
                    if (first.RequiresPhaseChoices) return [];
                    if (Resolve(result.Seat, first) is { } move) moves.Add(move);
                }
                catch (Exception error) { Report(result.Seat, error); }
            }
            // A missing seat's actions may enable its teammates. Do not end a
            // turn on the strength of a partial set of end-turn proposals.
            return moves.Count < seats.Count && moves.All(move => move.EndTurn) ? [] : moves;
        }
        finally { work = null; completed.Stop.Dispose(); }
    }

    private static List<SeatResult> Solve(List<(Player Seat, CombatSolver106Host.SeatInputs Inputs)> seats,
        KernelDecisionRequest budget, CancellationToken token)
    {
        var results = new List<SeatResult>(seats.Count);
        for (var i = 0; i < seats.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var remaining = budget.RemainingMs;
            if (remaining == 0) break;
            var (seat, inputs) = seats[i];
            try
            {
                var slice = Math.Max(1, remaining / (seats.Count - i));
                results.Add(new(seat, inputs.Solve(slice, token), null));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { results.Add(new(seat, null, error)); }
        }
        return results;
    }

    internal static CombatSolver106Decision? Resolve(Player seat, CombatSolver106ResolvedAction action)
    {
        if (action.RequiresPhaseChoices) return null;
        var target = action.Target;
        Player chooser = seat;
        string source;
        PotionModel? potion = null;
        switch (action.Kind)
        {
            case PlanActionKind.PlayCard when action.Card is { } card
                && seat.PlayerCombatState!.Hand.Cards.Contains(card) && card.CanPlayTargeting(target):
                source = card.Id.Entry;
                break;
            case PlanActionKind.UsePotion:
                if (action.PotionSlot < 0 || action.PotionSlot >= seat.PotionSlots.Count) return null;
                potion = seat.GetPotionAtSlotIndex(action.PotionSlot);
                if (potion is null || potion.Id.Entry != action.PotionId || !seat.CanUseOrRemovePotions
                    || potion.IsQueued || potion.HasBeenRemovedFromState || !potion.PassesCustomUsabilityCheck
                    || potion.Usage is not (PotionUsage.AnyTime or PotionUsage.CombatOnly)) return null;
                // Mirror PotionModel.EnqueueManualUse before binding the network action.
                if (target is null && potion.IsValidTarget(seat.Creature)) target = seat.Creature;
                if (!potion.IsValidTarget(target)) return null;
                if (potion is MegaCrit.Sts2.Core.Models.Potions.TouchOfInsanity && target?.Player is { } recipient)
                    chooser = recipient;
                source = potion.Id.Entry;
                break;
            case PlanActionKind.EndTurn:
                return new(seat, null, null, null, true, null);
            default:
                return null;
        }
        var choices = action.PlanChoices?.Select(plan => CombatSolver106ChoicePlan.ToContract(plan, chooser.NetId, source)).ToArray();
        return new(seat, action.Card, target, potion, false, choices);
    }

    internal void Cancel()
    {
        if (current is not { } pending) return;
        current = null;
        pending.Stop.Cancel();
        retiring = work!.ContinueWith(finished => { _ = finished.Exception; pending.Stop.Dispose(); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        work = null;
    }

    private static void Report(Player seat, Exception error) =>
        Log.Warn($"CoopBots cs106 solve failed for seat {seat.NetId}: {error.GetBaseException().Message}");
}
